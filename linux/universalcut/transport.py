from __future__ import annotations

import glob
import os
import socket
import subprocess
import termios
import threading
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, List, Optional

from .models import AppSettings


@dataclass
class UsbDeviceInfo:
    device_path: str
    display_name: str
    is_likely_plotter: bool = False

    def __str__(self) -> str:
        return self.display_name


_BAUD_MAP = {
    9600: termios.B9600,
    19200: termios.B19200,
    38400: termios.B38400,
    57600: termios.B57600,
    115200: termios.B115200,
}


def _read_sysfs_text(p: Path) -> str:
    try:
        return p.read_text(encoding="utf-8", errors="ignore").strip()
    except OSError:
        return ""


def _describe_usb_lp(dev_path: str) -> UsbDeviceInfo:
    name = Path(dev_path).name  # e.g. lp0
    sys_base = Path(f"/sys/class/usbmisc/{name}/device")
    vid = pid = serial = ""
    if sys_base.exists():
        parent = sys_base.resolve().parent
        vid = _read_sysfs_text(parent / "idVendor").upper()
        pid = _read_sysfs_text(parent / "idProduct").upper()
        serial = _read_sysfs_text(parent / "serial")

    is_plotter = False
    if vid == "0483" and pid in ("5750", "5740", "5720"):
        is_plotter = True
        label = f"Jinka / STM32 USB Plotter ({dev_path} - VID_{vid}&PID_{pid})"
    elif vid == "04A9":
        label = f"Canon USB Printer ({dev_path} - VID_{vid}&PID_{pid})"
    elif vid == "04B8":
        label = f"Epson USB Printer ({dev_path} - VID_{vid}&PID_{pid})"
    elif vid == "03F0":
        label = f"HP USB Printer ({dev_path} - VID_{vid}&PID_{pid})"
    elif vid == "04F9":
        label = f"Brother USB Printer ({dev_path} - VID_{vid}&PID_{pid})"
    elif vid and pid:
        is_plotter = True
        ser = f" - {serial}" if serial else ""
        label = f"USB Plotter/Printer ({dev_path} - VID_{vid}&PID_{pid}{ser})"
    else:
        is_plotter = True
        label = f"USB Plotter/Printer ({dev_path})"

    return UsbDeviceInfo(device_path=dev_path, display_name=label, is_likely_plotter=is_plotter)


def list_usb_plotters() -> List[UsbDeviceInfo]:
    devs = sorted(glob.glob("/dev/usb/lp*"))
    infos = [_describe_usb_lp(d) for d in devs]
    infos.sort(key=lambda x: (not x.is_likely_plotter, x.display_name.lower()))
    return infos


def list_serial_ports() -> List[str]:
    ports: List[str] = []
    for pattern in ("/dev/ttyUSB*", "/dev/ttyACM*", "/dev/ttyS*"):
        ports.extend(sorted(glob.glob(pattern)))
    return ports


def list_printers() -> List[str]:
    try:
        res = subprocess.run(["lpstat", "-p"], capture_output=True, text=True, check=False)
        if res.returncode != 0:
            return []
        printers: List[str] = []
        for line in res.stdout.splitlines():
            parts = line.split()
            if len(parts) >= 2 and parts[0].lower() == "printer":
                printers.append(parts[1])
        return printers
    except OSError:
        return []


def send_hpgl(
    settings: AppSettings,
    hpgl_data: str,
    on_progress: Optional[Callable[[int], None]] = None,
    cancel_event: Optional[threading.Event] = None,
) -> None:
    payload = hpgl_data.encode("ascii", errors="ignore")
    mode = (settings.transport_type or "Usb").lower()
    if mode == "usb":
        send_usb_direct(settings.usb_device_path, payload, on_progress, cancel_event)
    elif mode == "tcp":
        send_tcp(settings.tcp_ip, settings.tcp_port, payload, on_progress, cancel_event)
    elif mode == "printer":
        send_raw_printer(settings.printer_name, payload, on_progress, cancel_event)
    else:
        send_serial(settings.com_port, settings.baud_rate, settings.handshake, payload, on_progress, cancel_event)


def _check_cancel(cancel_event: Optional[threading.Event]) -> None:
    if cancel_event is not None and cancel_event.is_set():
        raise InterruptedError("Cancelled by user.")


def send_usb_direct(
    device_path: str,
    data: bytes,
    on_progress: Optional[Callable[[int], None]] = None,
    cancel_event: Optional[threading.Event] = None,
) -> None:
    if not device_path:
        raise ValueError("No USB plotter device selected. Click Refresh Devices under Plotter Output.")
    try:
        fd = os.open(device_path, os.O_WRONLY)
    except PermissionError as exc:
        raise PermissionError(
            f"Permission denied opening {device_path}. Add your user to the 'lp' group or install 99-universalcut-plotter.rules."
        ) from exc
    except OSError as exc:
        raise OSError(f"Could not open USB plotter {device_path}: {exc}") from exc

    try:
        offset = 0
        chunk_size = 512
        total = max(1, len(data))
        while offset < len(data):
            _check_cancel(cancel_event)
            chunk = data[offset : offset + chunk_size]
            written = os.write(fd, chunk)
            offset += max(1, written)
            if offset > len(data):
                offset = len(data)
            if on_progress:
                on_progress(int(offset * 100 / total))
    finally:
        os.close(fd)


def send_serial(
    port_name: str,
    baud_rate: int,
    handshake: str,
    data: bytes,
    on_progress: Optional[Callable[[int], None]] = None,
    cancel_event: Optional[threading.Event] = None,
) -> None:
    if not port_name:
        raise ValueError("No serial port selected.")
    baud_const = _BAUD_MAP.get(baud_rate, termios.B38400)

    try:
        fd = os.open(port_name, os.O_RDWR | os.O_NOCTTY)
    except PermissionError as exc:
        raise PermissionError(
            f"Permission denied opening {port_name}. Add your user to the 'dialout' or 'uucp' group."
        ) from exc

    try:
        attrs = termios.tcgetattr(fd)
        # Raw 8N1 mode
        attrs[0] = 0  # iflag
        attrs[1] = 0  # oflag
        attrs[2] = termios.CS8 | termios.CREAD | termios.CLOCAL
        attrs[3] = 0  # lflag

        hs = (handshake or "None").lower()
        if hs == "requesttosend" and hasattr(termios, "CRTSCTS"):
            attrs[2] |= termios.CRTSCTS
        elif hs == "xonxoff":
            attrs[0] |= termios.IXON | termios.IXOFF

        attrs[4] = baud_const  # ispeed
        attrs[5] = baud_const  # ospeed
        termios.tcsetattr(fd, termios.TCSANOW, attrs)

        offset = 0
        chunk_size = 256
        total = max(1, len(data))
        while offset < len(data):
            _check_cancel(cancel_event)
            chunk = data[offset : offset + chunk_size]
            written = os.write(fd, chunk)
            offset += max(1, written)
            if offset > len(data):
                offset = len(data)
            if on_progress:
                on_progress(int(offset * 100 / total))
        termios.tcdrain(fd)
    finally:
        os.close(fd)


def send_tcp(
    ip: str,
    port: int,
    data: bytes,
    on_progress: Optional[Callable[[int], None]] = None,
    cancel_event: Optional[threading.Event] = None,
) -> None:
    host = (ip or "").strip()
    if not host:
        raise ValueError("TCP/IP address is empty.")
    if port <= 0 or port > 65535:
        raise ValueError("TCP port must be between 1 and 65535.")

    with socket.create_connection((host, port), timeout=5.0) as sock:
        sock.settimeout(5.0)
        offset = 0
        chunk_size = 1024
        total = max(1, len(data))
        while offset < len(data):
            _check_cancel(cancel_event)
            chunk = data[offset : offset + chunk_size]
            sock.sendall(chunk)
            offset += len(chunk)
            if on_progress:
                on_progress(int(offset * 100 / total))


def send_raw_printer(
    printer_name: str,
    data: bytes,
    on_progress: Optional[Callable[[int], None]] = None,
    cancel_event: Optional[threading.Event] = None,
) -> None:
    if not printer_name:
        raise ValueError("No CUPS printer/plotter queue selected.")
    _check_cancel(cancel_event)
    proc = subprocess.Popen(
        ["lp", "-d", printer_name, "-o", "raw", "-t", "UniversalCut HPGL Job"],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    )
    assert proc.stdin is not None
    offset = 0
    chunk_size = 4096
    total = max(1, len(data))
    try:
        while offset < len(data):
            _check_cancel(cancel_event)
            chunk = data[offset : offset + chunk_size]
            proc.stdin.write(chunk)
            offset += len(chunk)
            if on_progress:
                on_progress(int(offset * 100 / total))
        proc.stdin.close()
        _, err = proc.communicate(timeout=15)
        if proc.returncode != 0:
            raise RuntimeError(f"lp failed (code {proc.returncode}): {err.decode('utf-8', errors='ignore').strip()}")
    except InterruptedError:
        proc.terminate()
        raise
