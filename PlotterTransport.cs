using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing.Printing;
using System.IO.Ports;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UniversalCut
{
    public sealed class UsbDeviceInfo
    {
        public string DevicePath { get; set; }
        public string DisplayName { get; set; }
        public bool IsLikelyPlotter { get; set; }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    public static class PlotterTransport
    {
        // GUID_DEVINTERFACE_USBPRINT: {28d78fad-5a12-11d1-ae5b-0000f803a8c2}
        private static readonly Guid GuidDevInterfaceUsbPrint = new Guid("28d78fad-5a12-11d1-ae5b-0000f803a8c2");

        public static List<UsbDeviceInfo> ListUsbPlotters()
        {
            List<UsbDeviceInfo> list = new List<UsbDeviceInfo>();
            Guid guid = GuidDevInterfaceUsbPrint;
            IntPtr hInfo = SetupApi.SetupDiGetClassDevs(
                ref guid,
                IntPtr.Zero,
                IntPtr.Zero,
                SetupApi.DIGCF_PRESENT | SetupApi.DIGCF_DEVICEINTERFACE);

            if (hInfo == IntPtr.Zero || hInfo == new IntPtr(-1))
                return list;

            try
            {
                uint index = 0;
                while (true)
                {
                    SetupApi.SP_DEVICE_INTERFACE_DATA ifData = new SetupApi.SP_DEVICE_INTERFACE_DATA();
                    ifData.cbSize = (uint)Marshal.SizeOf(typeof(SetupApi.SP_DEVICE_INTERFACE_DATA));
                    if (!SetupApi.SetupDiEnumDeviceInterfaces(hInfo, IntPtr.Zero, ref guid, index, ref ifData))
                        break;
                    index++;

                    uint requiredSize = 0;
                    SetupApi.SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, IntPtr.Zero, 0, out requiredSize, IntPtr.Zero);
                    if (requiredSize == 0) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                    try
                    {
                        // cbSize is 8 on 64-bit Windows, 6 (Unicode) / 5 (ANSI) on 32-bit
                        int cbSize = (IntPtr.Size == 8) ? 8 : 6;
                        Marshal.WriteInt32(detailBuf, cbSize);

                        if (SetupApi.SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, detailBuf, requiredSize, out requiredSize, IntPtr.Zero))
                        {
                            string path = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                            if (!string.IsNullOrEmpty(path))
                            {
                                UsbDeviceInfo info = DescribeUsbPrintPath(path);
                                list.Add(info);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            finally
            {
                SetupApi.SetupDiDestroyDeviceInfoList(hInfo);
            }

            list.Sort((a, b) =>
            {
                if (a.IsLikelyPlotter != b.IsLikelyPlotter) return a.IsLikelyPlotter ? -1 : 1;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static UsbDeviceInfo DescribeUsbPrintPath(string path)
        {
            string upper = path.ToUpperInvariant();
            string vid = "", pid = "", serial = "";
            Match mv = Regex.Match(upper, @"VID_([0-9A-F]{4})");
            Match mp = Regex.Match(upper, @"PID_([0-9A-F]{4})");
            if (mv.Success) vid = mv.Groups[1].Value;
            if (mp.Success) pid = mp.Groups[1].Value;

            // Extract instance segment after PID_xxxx#
            Match ms = Regex.Match(upper, @"PID_[0-9A-F]{4}(?:&[^#]+)?#([^#]+)#");
            if (ms.Success) serial = ms.Groups[1].Value;

            bool isPlotter = false;
            string label;
            if (vid == "0483" && (pid == "5750" || pid == "5740" || pid == "5720"))
            {
                isPlotter = true;
                label = string.Format("Jinka / STM32 USB Plotter (VID_{0}&PID_{1} - {2})", vid, pid, serial);
            }
            else if (vid == "04A9")
            {
                label = string.Format("Canon USB Printer (VID_{0}&PID_{1})", vid, pid);
            }
            else if (vid == "04B8")
            {
                label = string.Format("Epson USB Printer (VID_{0}&PID_{1})", vid, pid);
            }
            else if (vid == "03F0")
            {
                label = string.Format("HP USB Printer (VID_{0}&PID_{1})", vid, pid);
            }
            else if (vid == "04F9")
            {
                label = string.Format("Brother USB Printer (VID_{0}&PID_{1})", vid, pid);
            }
            else
            {
                isPlotter = true; // Unknown/generic USBPRINT device might be a cutter
                label = string.Format("USB Plotter/Printer (VID_{0}&PID_{1} - {2})", vid, pid, serial);
            }

            return new UsbDeviceInfo
            {
                DevicePath = path,
                DisplayName = label,
                IsLikelyPlotter = isPlotter
            };
        }

        public static string[] ListComPorts()
        {
            try
            {
                string[] ports = SerialPort.GetPortNames();
                Array.Sort(ports, StringComparer.OrdinalIgnoreCase);
                return ports;
            }
            catch
            {
                return new string[0];
            }
        }

        public static string[] ListPrinters()
        {
            List<string> list = new List<string>();
            try
            {
                foreach (string name in PrinterSettings.InstalledPrinters)
                    list.Add(name);
            }
            catch { }
            return list.ToArray();
        }

        public static void Send(AppSettings settings, string hpglData, Action<int> onProgress, CancellationToken ct)
        {
            byte[] payload = Encoding.ASCII.GetBytes(hpglData);
            string mode = (settings.TransportType ?? "Usb").ToLowerInvariant();
            if (mode == "usb")
                SendUsbDirect(settings.UsbDevicePath, payload, onProgress, ct);
            else if (mode == "tcp")
                SendTcp(settings.TcpIp, settings.TcpPort, payload, onProgress, ct);
            else if (mode == "printer")
                SendRawPrinter(settings.PrinterName, payload, onProgress, ct);
            else
                SendSerial(settings.ComPort, settings.BaudRate, settings.Handshake, payload, onProgress, ct);
        }

        public static void SendUsbDirect(string devicePath, byte[] data, Action<int> onProgress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(devicePath))
                throw new InvalidOperationException("No USB plotter device selected. Click Refresh Devices under Plotter Output.");

            SafeFileHandle handle = Kernel32.CreateFile(
                devicePath,
                Kernel32.GENERIC_WRITE,
                Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Kernel32.OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, "Could not open USB plotter device (Win32 error " + err + "). Make sure it is powered on and not held by CutToolPro.");
            }

            using (handle)
            {
                int offset = 0;
                const int chunkSize = 512;
                while (offset < data.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = Math.Min(chunkSize, data.Length - offset);
                    byte[] chunk = new byte[n];
                    Buffer.BlockCopy(data, offset, chunk, 0, n);

                    uint written;
                    if (!Kernel32.WriteFile(handle, chunk, (uint)n, out written, IntPtr.Zero))
                    {
                        int err = Marshal.GetLastWin32Error();
                        throw new Win32Exception(err, "USB write failed (Win32 error " + err + ").");
                    }

                    offset += (int)Math.Max(1u, written);
                    if (offset > data.Length) offset = data.Length;
                    if (onProgress != null)
                        onProgress((int)((long)offset * 100 / Math.Max(1, data.Length)));
                }
            }
        }

        public static void SendSerial(
            string portName, int baudRate, string handshakeName, byte[] data,
            Action<int> onProgress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(portName))
                throw new InvalidOperationException("No COM port selected.");

            Handshake hs = Handshake.None;
            if (string.Equals(handshakeName, "RequestToSend", StringComparison.OrdinalIgnoreCase))
                hs = Handshake.RequestToSend;
            else if (string.Equals(handshakeName, "XOnXOff", StringComparison.OrdinalIgnoreCase))
                hs = Handshake.XOnXOff;

            using (SerialPort sp = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One))
            {
                sp.Handshake = hs;
                sp.WriteTimeout = 5000;
                sp.ReadTimeout = 2000;
                sp.DtrEnable = true;
                sp.RtsEnable = true;
                sp.Open();

                int offset = 0;
                const int chunkSize = 256;
                while (offset < data.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = Math.Min(chunkSize, data.Length - offset);
                    sp.Write(data, offset, n);
                    offset += n;
                    if (onProgress != null)
                        onProgress((int)((long)offset * 100 / Math.Max(1, data.Length)));
                }
            }
        }

        public static void SendTcp(
            string ip, int port, byte[] data, Action<int> onProgress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(ip))
                throw new InvalidOperationException("TCP/IP address is empty.");
            if (port <= 0 || port > 65535)
                throw new InvalidOperationException("TCP port must be between 1 and 65535.");

            using (TcpClient client = new TcpClient())
            {
                client.SendTimeout = 5000;
                client.ReceiveTimeout = 5000;
                IAsyncResult ar = client.BeginConnect(ip.Trim(), port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(5000))
                    throw new TimeoutException("Timed out connecting to " + ip + ":" + port);
                client.EndConnect(ar);

                using (NetworkStream ns = client.GetStream())
                {
                    int offset = 0;
                    const int chunkSize = 1024;
                    while (offset < data.Length)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = Math.Min(chunkSize, data.Length - offset);
                        ns.Write(data, offset, n);
                        offset += n;
                        if (onProgress != null)
                            onProgress((int)((long)offset * 100 / Math.Max(1, data.Length)));
                    }
                    ns.Flush();
                }
            }
        }

        public static void SendRawPrinter(
            string printerName, byte[] data, Action<int> onProgress, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(printerName))
                throw new InvalidOperationException("No Windows printer/plotter queue selected.");

            IntPtr hPrinter;
            if (!RawPrinterHelper.OpenPrinter(printerName, out hPrinter, IntPtr.Zero))
                throw new InvalidOperationException("Could not open printer: " + printerName);

            try
            {
                RawPrinterHelper.DOCINFOA di = new RawPrinterHelper.DOCINFOA
                {
                    pDocName = "UniversalCut HPGL Job",
                    pDataType = "RAW"
                };

                if (!RawPrinterHelper.StartDocPrinter(hPrinter, 1, di))
                    throw new InvalidOperationException("StartDocPrinter failed for: " + printerName);

                try
                {
                    if (!RawPrinterHelper.StartPagePrinter(hPrinter))
                        throw new InvalidOperationException("StartPagePrinter failed for: " + printerName);

                    try
                    {
                        int offset = 0;
                        const int chunkSize = 4096;
                        while (offset < data.Length)
                        {
                            ct.ThrowIfCancellationRequested();
                            int n = Math.Min(chunkSize, data.Length - offset);
                            byte[] chunk = new byte[n];
                            Buffer.BlockCopy(data, offset, chunk, 0, n);

                            IntPtr pBytes = Marshal.AllocCoTaskMem(n);
                            try
                            {
                                Marshal.Copy(chunk, 0, pBytes, n);
                                int written;
                                if (!RawPrinterHelper.WritePrinter(hPrinter, pBytes, n, out written))
                                    throw new InvalidOperationException("WritePrinter failed while sending HPGL.");
                            }
                            finally
                            {
                                Marshal.FreeCoTaskMem(pBytes);
                            }

                            offset += n;
                            if (onProgress != null)
                                onProgress((int)((long)offset * 100 / Math.Max(1, data.Length)));
                        }
                    }
                    finally { RawPrinterHelper.EndPagePrinter(hPrinter); }
                }
                finally { RawPrinterHelper.EndDocPrinter(hPrinter); }
            }
            finally { RawPrinterHelper.ClosePrinter(hPrinter); }
        }

        private static class Kernel32
        {
            public const uint GENERIC_WRITE = 0x40000000;
            public const uint FILE_SHARE_READ = 1;
            public const uint FILE_SHARE_WRITE = 2;
            public const uint OPEN_EXISTING = 3;

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern SafeFileHandle CreateFile(
                string lpFileName, uint dwDesiredAccess, uint dwShareMode,
                IntPtr lpSecurityAttributes, uint dwCreationDisposition,
                uint dwFlagsAndAttributes, IntPtr hTemplateFile);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern bool WriteFile(
                SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite,
                out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);
        }

        private static class SetupApi
        {
            public const uint DIGCF_PRESENT = 0x00000002;
            public const uint DIGCF_DEVICEINTERFACE = 0x00000010;

            [StructLayout(LayoutKind.Sequential)]
            public struct SP_DEVICE_INTERFACE_DATA
            {
                public uint cbSize;
                public Guid InterfaceClassGuid;
                public uint Flags;
                public IntPtr Reserved;
            }

            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr SetupDiGetClassDevs(
                ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern bool SetupDiEnumDeviceInterfaces(
                IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid,
                uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool SetupDiGetDeviceInterfaceDetail(
                IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
                IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize,
                out uint requiredSize, IntPtr deviceInfoData);

            [DllImport("setupapi.dll", SetLastError = true)]
            public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
        }

        private static class RawPrinterHelper
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
            public class DOCINFOA
            {
                [MarshalAs(UnmanagedType.LPStr)] public string pDocName;
                [MarshalAs(UnmanagedType.LPStr)] public string pOutputFile;
                [MarshalAs(UnmanagedType.LPStr)] public string pDataType;
            }

            [DllImport("winspool.Drv", EntryPoint = "OpenPrinterA", SetLastError = true, CharSet = CharSet.Ansi)]
            public static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);
            [DllImport("winspool.Drv", EntryPoint = "ClosePrinter", SetLastError = true)]
            public static extern bool ClosePrinter(IntPtr hPrinter);
            [DllImport("winspool.Drv", EntryPoint = "StartDocPrinterA", SetLastError = true, CharSet = CharSet.Ansi)]
            public static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In, MarshalAs(UnmanagedType.LPStruct)] DOCINFOA di);
            [DllImport("winspool.Drv", EntryPoint = "EndDocPrinter", SetLastError = true)]
            public static extern bool EndDocPrinter(IntPtr hPrinter);
            [DllImport("winspool.Drv", EntryPoint = "StartPagePrinter", SetLastError = true)]
            public static extern bool StartPagePrinter(IntPtr hPrinter);
            [DllImport("winspool.Drv", EntryPoint = "EndPagePrinter", SetLastError = true)]
            public static extern bool EndPagePrinter(IntPtr hPrinter);
            [DllImport("winspool.Drv", EntryPoint = "WritePrinter", SetLastError = true)]
            public static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);
        }
    }
}
