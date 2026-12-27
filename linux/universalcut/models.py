from __future__ import annotations

import json
import os
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Dict, List, Tuple


@dataclass
class PointD:
    x: float
    y: float


@dataclass
class CutPath:
    points: List[PointD] = field(default_factory=list)
    closed: bool = False

    def clone(self) -> "CutPath":
        return CutPath(points=[PointD(p.x, p.y) for p in self.points], closed=self.closed)


@dataclass
class CutJob:
    source_name: str = ""
    paths: List[CutPath] = field(default_factory=list)
    has_bounds_override: bool = False
    bound_min_x: float = 0.0
    bound_min_y: float = 0.0
    bound_max_x: float = 0.0
    bound_max_y: float = 0.0

    def compute_raw_bounds(self) -> Tuple[float, float, float, float]:
        min_x = float("inf")
        min_y = float("inf")
        max_x = float("-inf")
        max_y = float("-inf")

        for p in self.paths:
            for pt in p.points:
                if pt.x < min_x:
                    min_x = pt.x
                if pt.x > max_x:
                    max_x = pt.x
                if pt.y < min_y:
                    min_y = pt.y
                if pt.y > max_y:
                    max_y = pt.y

        if min_x > max_x:
            return (0.0, 0.0, 0.0, 0.0)
        return (min_x, min_y, max_x, max_y)


@dataclass
class ProcessedJob:
    paths: List[CutPath] = field(default_factory=list)
    width_mm: float = 0.0
    height_mm: float = 0.0
    width_units: int = 0
    height_units: int = 0
    max_x_units: int = 0
    min_y_units: int = 0
    point_count: int = 0
    cut_length_mm: float = 0.0
    travel_length_mm: float = 0.0
    hpgl: str = ""
    tb_hpgl: str = ""


@dataclass
class AppSettings:
    last_document: str = ""
    quick_folder: str = ""
    auto_reload: bool = True

    # Registration marks (mm)
    mark_size_mm: float = 5.0
    mark_offset_x_mm: float = 5.0
    mark_offset_y_mm: float = 5.0
    mark_thickness_mm: float = 0.6
    clear_existing_marks: bool = True
    use_multi_marks: bool = False
    multi_mark_x_count: int = 2
    multi_mark_y_count: int = 2

    # Contour (mm)
    contour_offset_mm: float = 2.0
    contour_round_corners: bool = True
    clear_existing_contour: bool = True

    # Geometry / cutter processing
    curve_flatness_mm: float = 0.08
    include_marks_bounds: bool = True
    auto_cut_trace_layer: bool = True
    margin_mm: float = 0.0
    rotate_90: bool = True  # Matches Jinka TURN=1 roll-feed axis
    mirror_x: bool = False
    mirror_y: bool = False
    offset_x_mm: float = 0.0
    offset_y_mm: float = 0.0
    calib_offset_x_mm: float = 0.0
    calib_offset_y_mm: float = 0.0
    calib_scale_x_pct: float = 100.0
    calib_scale_y_pct: float = 100.0
    enable_blade_offset: bool = True
    blade_offset_mm: float = 0.25
    enable_closed_overcut: bool = True
    closed_overcut_mm: float = 0.40
    show_travel_moves: bool = True
    include_tb_header: bool = True  # Jinka TB25,W,H;CT1; laser mark scan
    include_speed_force: bool = False
    cut_speed: int = 30
    cut_force: int = 80

    # Plotter transport: Usb | Serial | Tcp | Printer
    transport_type: str = "Usb"
    usb_device_path: str = ""
    com_port: str = "/dev/ttyUSB0"
    baud_rate: int = 38400
    handshake: str = "None"  # None | RequestToSend | XOnXOff
    tcp_ip: str = "192.168.1.88"
    tcp_port: int = 9100
    printer_name: str = ""

    @staticmethod
    def settings_path() -> Path:
        xdg = os.environ.get("XDG_CONFIG_HOME")
        base = Path(xdg) if xdg else Path.home() / ".config"
        return base / "UniversalCut" / "settings.ini"

    @classmethod
    def load(cls, path: Path | None = None) -> "AppSettings":
        s = cls()
        p = path or cls.settings_path()
        if not p.exists():
            return s

        m: Dict[str, str] = {}
        try:
            for raw in p.read_text(encoding="utf-8").splitlines():
                line = raw.strip()
                if not line or line.startswith(("#", ";", "[")):
                    continue
                if "=" not in line:
                    continue
                k, v = line.split("=", 1)
                m[k.strip().lower()] = v.strip()
        except OSError:
            return s

        def get_str(k: str, default: str) -> str:
            return m.get(k.lower(), default)

        def get_dbl(k: str, default: float) -> float:
            v = m.get(k.lower())
            if v is None:
                return default
            try:
                return float(v)
            except ValueError:
                return default

        def get_int(k: str, default: int) -> int:
            v = m.get(k.lower())
            if v is None:
                return default
            try:
                return int(v)
            except ValueError:
                return default

        def get_bool(k: str, default: bool) -> bool:
            v = m.get(k.lower())
            if v is None:
                return default
            vl = v.strip().lower()
            if vl in ("1", "true", "yes"):
                return True
            if vl in ("0", "false", "no"):
                return False
            return default

        s.last_document = get_str("LastDocument", s.last_document)
        s.quick_folder = get_str("QuickFolder", s.quick_folder)
        s.auto_reload = get_bool("AutoReload", s.auto_reload)

        s.mark_size_mm = get_dbl("MarkSizeMm", s.mark_size_mm)
        s.mark_offset_x_mm = get_dbl("MarkOffsetXMm", s.mark_offset_x_mm)
        s.mark_offset_y_mm = get_dbl("MarkOffsetYMm", s.mark_offset_y_mm)
        s.mark_thickness_mm = get_dbl("MarkThicknessMm", s.mark_thickness_mm)
        s.clear_existing_marks = get_bool("ClearExistingMarks", s.clear_existing_marks)
        s.use_multi_marks = get_bool("UseMultiMarks", s.use_multi_marks)
        s.multi_mark_x_count = get_int("MultiMarkXCount", s.multi_mark_x_count)
        s.multi_mark_y_count = get_int("MultiMarkYCount", s.multi_mark_y_count)

        s.contour_offset_mm = get_dbl("ContourOffsetMm", s.contour_offset_mm)
        s.contour_round_corners = get_bool("ContourRoundCorners", s.contour_round_corners)
        s.clear_existing_contour = get_bool("ClearExistingContour", s.clear_existing_contour)

        s.curve_flatness_mm = get_dbl("CurveFlatnessMm", s.curve_flatness_mm)
        s.include_marks_bounds = get_bool("IncludeMarksBounds", s.include_marks_bounds)
        s.auto_cut_trace_layer = get_bool("AutoCutTraceLayer", s.auto_cut_trace_layer)
        s.margin_mm = get_dbl("MarginMm", s.margin_mm)
        s.rotate_90 = get_bool("Rotate90", s.rotate_90)
        s.mirror_x = get_bool("MirrorX", s.mirror_x)
        s.mirror_y = get_bool("MirrorY", s.mirror_y)
        s.offset_x_mm = get_dbl("OffsetXMm", s.offset_x_mm)
        s.offset_y_mm = get_dbl("OffsetYMm", s.offset_y_mm)
        s.calib_offset_x_mm = get_dbl("CalibOffsetXMm", s.calib_offset_x_mm)
        s.calib_offset_y_mm = get_dbl("CalibOffsetYMm", s.calib_offset_y_mm)
        s.calib_scale_x_pct = get_dbl("CalibScaleXPct", s.calib_scale_x_pct)
        s.calib_scale_y_pct = get_dbl("CalibScaleYPct", s.calib_scale_y_pct)
        s.enable_blade_offset = get_bool("EnableBladeOffset", s.enable_blade_offset)
        s.blade_offset_mm = get_dbl("BladeOffsetMm", s.blade_offset_mm)
        s.enable_closed_overcut = get_bool("EnableClosedOvercut", s.enable_closed_overcut)
        s.closed_overcut_mm = get_dbl("ClosedOvercutMm", s.closed_overcut_mm)
        s.show_travel_moves = get_bool("ShowTravelMoves", s.show_travel_moves)
        s.include_tb_header = get_bool("IncludeTbHeader", s.include_tb_header)
        s.include_speed_force = get_bool("IncludeSpeedForce", s.include_speed_force)
        s.cut_speed = get_int("CutSpeed", s.cut_speed)
        s.cut_force = get_int("CutForce", s.cut_force)

        s.transport_type = get_str("TransportType", s.transport_type)
        s.usb_device_path = get_str("UsbDevicePath", s.usb_device_path)
        s.com_port = get_str("ComPort", s.com_port)
        s.baud_rate = get_int("BaudRate", s.baud_rate)
        s.handshake = get_str("Handshake", s.handshake)
        s.tcp_ip = get_str("TcpIp", s.tcp_ip)
        s.tcp_port = get_int("TcpPort", s.tcp_port)
        s.printer_name = get_str("PrinterName", s.printer_name)
        return s

    def save(self, path: Path | None = None) -> None:
        p = path or self.settings_path()
        p.parent.mkdir(parents=True, exist_ok=True)

        def f(v: float) -> str:
            return f"{v:.4f}".rstrip("0").rstrip(".") or "0"

        def b(v: bool) -> str:
            return "1" if v else "0"

        lines = [
            "[UniversalCut]",
            f"LastDocument={self.last_document or ''}",
            f"QuickFolder={self.quick_folder or ''}",
            f"AutoReload={b(self.auto_reload)}",
            f"MarkSizeMm={f(self.mark_size_mm)}",
            f"MarkOffsetXMm={f(self.mark_offset_x_mm)}",
            f"MarkOffsetYMm={f(self.mark_offset_y_mm)}",
            f"MarkThicknessMm={f(self.mark_thickness_mm)}",
            f"ClearExistingMarks={b(self.clear_existing_marks)}",
            f"UseMultiMarks={b(self.use_multi_marks)}",
            f"MultiMarkXCount={self.multi_mark_x_count}",
            f"MultiMarkYCount={self.multi_mark_y_count}",
            f"ContourOffsetMm={f(self.contour_offset_mm)}",
            f"ContourRoundCorners={b(self.contour_round_corners)}",
            f"ClearExistingContour={b(self.clear_existing_contour)}",
            f"CurveFlatnessMm={f(self.curve_flatness_mm)}",
            f"IncludeMarksBounds={b(self.include_marks_bounds)}",
            f"AutoCutTraceLayer={b(self.auto_cut_trace_layer)}",
            f"MarginMm={f(self.margin_mm)}",
            f"Rotate90={b(self.rotate_90)}",
            f"MirrorX={b(self.mirror_x)}",
            f"MirrorY={b(self.mirror_y)}",
            f"OffsetXMm={f(self.offset_x_mm)}",
            f"OffsetYMm={f(self.offset_y_mm)}",
            f"CalibOffsetXMm={f(self.calib_offset_x_mm)}",
            f"CalibOffsetYMm={f(self.calib_offset_y_mm)}",
            f"CalibScaleXPct={f(self.calib_scale_x_pct)}",
            f"CalibScaleYPct={f(self.calib_scale_y_pct)}",
            f"EnableBladeOffset={b(self.enable_blade_offset)}",
            f"BladeOffsetMm={f(self.blade_offset_mm)}",
            f"EnableClosedOvercut={b(self.enable_closed_overcut)}",
            f"ClosedOvercutMm={f(self.closed_overcut_mm)}",
            f"ShowTravelMoves={b(self.show_travel_moves)}",
            f"IncludeTbHeader={b(self.include_tb_header)}",
            f"IncludeSpeedForce={b(self.include_speed_force)}",
            f"CutSpeed={self.cut_speed}",
            f"CutForce={self.cut_force}",
            f"TransportType={self.transport_type or 'Usb'}",
            f"UsbDevicePath={self.usb_device_path or ''}",
            f"ComPort={self.com_port or '/dev/ttyUSB0'}",
            f"BaudRate={self.baud_rate}",
            f"Handshake={self.handshake or 'None'}",
            f"TcpIp={self.tcp_ip or '192.168.1.88'}",
            f"TcpPort={self.tcp_port}",
            f"PrinterName={self.printer_name or ''}",
        ]
        p.write_text("\n".join(lines) + "\n", encoding="utf-8")


MARK_PROFILE_FIELDS = (
    "mark_size_mm",
    "mark_offset_x_mm",
    "mark_offset_y_mm",
    "mark_thickness_mm",
    "clear_existing_marks",
    "use_multi_marks",
    "multi_mark_x_count",
    "multi_mark_y_count",
    "contour_offset_mm",
    "contour_round_corners",
    "clear_existing_contour",
)

DEFAULT_MARK_PROFILES: Dict[str, Dict[str, Any]] = {
    "Sticker Sheet (8mm / 1.0mm)": {
        "mark_size_mm": 8.0,
        "mark_offset_x_mm": 8.0,
        "mark_offset_y_mm": 8.0,
        "mark_thickness_mm": 1.0,
        "clear_existing_marks": True,
        "use_multi_marks": False,
        "multi_mark_x_count": 2,
        "multi_mark_y_count": 2,
        "contour_offset_mm": 2.0,
        "contour_round_corners": True,
        "clear_existing_contour": True,
    },
    "Crease / Large (20mm / 1.0mm)": {
        "mark_size_mm": 20.0,
        "mark_offset_x_mm": 12.0,
        "mark_offset_y_mm": 12.0,
        "mark_thickness_mm": 1.0,
        "clear_existing_marks": True,
        "use_multi_marks": False,
        "multi_mark_x_count": 2,
        "multi_mark_y_count": 2,
        "contour_offset_mm": 2.0,
        "contour_round_corners": True,
        "clear_existing_contour": True,
    },
    "Compact (5mm / 0.6mm)": {
        "mark_size_mm": 5.0,
        "mark_offset_x_mm": 5.0,
        "mark_offset_y_mm": 5.0,
        "mark_thickness_mm": 0.6,
        "clear_existing_marks": True,
        "use_multi_marks": False,
        "multi_mark_x_count": 2,
        "multi_mark_y_count": 2,
        "contour_offset_mm": 2.0,
        "contour_round_corners": True,
        "clear_existing_contour": True,
    },
}


class MarkProfileStore:
    @staticmethod
    def profiles_path() -> Path:
        return AppSettings.settings_path().parent / "mark_profiles.json"

    @classmethod
    def load_all(cls, path: Path | None = None) -> Dict[str, Dict[str, Any]]:
        p = path or cls.profiles_path()
        if not p.exists():
            return {k: dict(v) for k, v in DEFAULT_MARK_PROFILES.items()}
        try:
            data = json.loads(p.read_text(encoding="utf-8"))
            if isinstance(data, dict) and data:
                return data
        except (OSError, json.JSONDecodeError):
            pass
        return {k: dict(v) for k, v in DEFAULT_MARK_PROFILES.items()}

    @classmethod
    def save_all(cls, profiles: Dict[str, Dict[str, Any]], path: Path | None = None) -> None:
        p = path or cls.profiles_path()
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(json.dumps(profiles, indent=2) + "\n", encoding="utf-8")

    @classmethod
    def extract_from_settings(cls, s: AppSettings) -> Dict[str, Any]:
        return {k: getattr(s, k) for k in MARK_PROFILE_FIELDS}

    @classmethod
    def apply_to_settings(cls, profile: Dict[str, Any], s: AppSettings) -> None:
        for k in MARK_PROFILE_FIELDS:
            if k in profile:
                setattr(s, k, profile[k])
