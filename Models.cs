using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace UniversalCut
{
    public struct PointD
    {
        public double X;
        public double Y;

        public PointD(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    public sealed class CutPath
    {
        public List<PointD> Points = new List<PointD>();
        public bool Closed { get; set; }

        public CutPath Clone()
        {
            CutPath c = new CutPath();
            c.Closed = Closed;
            c.Points.AddRange(Points);
            return c;
        }
    }

    public sealed class CutJob
    {
        public string SourceName = "";
        public List<CutPath> Paths = new List<CutPath>();
        public bool HasBoundsOverride;
        public double BoundMinX;
        public double BoundMinY;
        public double BoundMaxX;
        public double BoundMaxY;

        public void ComputeRawBounds(out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = double.MaxValue;
            minY = double.MaxValue;
            maxX = double.MinValue;
            maxY = double.MinValue;

            foreach (CutPath p in Paths)
            {
                foreach (PointD pt in p.Points)
                {
                    if (pt.X < minX) minX = pt.X;
                    if (pt.X > maxX) maxX = pt.X;
                    if (pt.Y < minY) minY = pt.Y;
                    if (pt.Y > maxY) maxY = pt.Y;
                }
            }

            if (minX > maxX)
            {
                minX = minY = maxX = maxY = 0;
            }
        }
    }

    public sealed class ProcessedJob
    {
        public List<CutPath> Paths = new List<CutPath>();
        public double WidthMm;
        public double HeightMm;
        public int WidthUnits;
        public int HeightUnits;
        public int MaxXUnits;
        public int MinYUnits;
        public int PointCount;
        public double CutLengthMm;
        public double TravelLengthMm;
        public string Hpgl = "";
        public string TbHpgl = "";
    }

    public sealed class AppSettings
    {
        public string PreferredProgId = "";

        // Registration marks (mm)
        public double MarkSizeMm = 5.0;
        public double MarkOffsetXMm = 5.0;
        public double MarkOffsetYMm = 5.0;
        public double MarkThicknessMm = 0.6;
        public bool ClearExistingMarks = true;
        public bool UseMultiMarks = false;
        public int MultiMarkXCount = 2;
        public int MultiMarkYCount = 2;

        // Contour (mm)
        public double ContourOffsetMm = 2.0;
        public bool ContourRoundCorners = true;
        public bool ClearExistingContour = true;

        // Geometry / cutter processing
        public double CurveFlatnessMm = 0.08;
        public bool IncludeMarksBounds = true;
        public bool AutoCutTraceLayer = true;
        public double MarginMm = 0.0;
        public bool Rotate90 = true; // Matches Jinka TURN=1 roll-feed axis
        public bool MirrorX = false;
        public bool MirrorY = false;
        public double OffsetXMm = 0.0;
        public double OffsetYMm = 0.0;
        public double CalibOffsetXMm = 0.0;
        public double CalibOffsetYMm = 0.0;
        public double CalibScaleXPct = 100.0;
        public double CalibScaleYPct = 100.0;
        public bool EnableBladeOffset = true;
        public double BladeOffsetMm = 0.25;
        public bool EnableClosedOvercut = true;
        public double ClosedOvercutMm = 0.40;
        public bool ShowTravelMoves = true;
        public bool IncludeTbHeader = true; // Jinka TB25,W,H;CT1; laser mark scan
        public bool IncludeSpeedForce = false;
        public int CutSpeed = 30;
        public int CutForce = 80;

        // Plotter transport
        // Usb | Serial | Tcp | Printer
        public string TransportType = "Usb";
        public string UsbDevicePath = "";
        public string ComPort = "COM1";
        public int BaudRate = 38400;
        public string Handshake = "None"; // None | RequestToSend | XOnXOff
        public string TcpIp = "192.168.1.88";
        public int TcpPort = 9100;
        public string PrinterName = "";

        public static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "UniversalCut");
                return Path.Combine(dir, "settings.ini");
            }
        }

        public static AppSettings Load()
        {
            AppSettings s = new AppSettings();
            string path = SettingsPath;
            if (!File.Exists(path)) return s;

            Dictionary<string, string> m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("["))
                    continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                m[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }

            s.PreferredProgId = GetStr(m, "PreferredProgId", s.PreferredProgId);
            s.MarkSizeMm = GetDbl(m, "MarkSizeMm", s.MarkSizeMm);
            s.MarkOffsetXMm = GetDbl(m, "MarkOffsetXMm", s.MarkOffsetXMm);
            s.MarkOffsetYMm = GetDbl(m, "MarkOffsetYMm", s.MarkOffsetYMm);
            s.MarkThicknessMm = GetDbl(m, "MarkThicknessMm", s.MarkThicknessMm);
            s.ClearExistingMarks = GetBool(m, "ClearExistingMarks", s.ClearExistingMarks);
            s.UseMultiMarks = GetBool(m, "UseMultiMarks", s.UseMultiMarks);
            s.MultiMarkXCount = GetInt(m, "MultiMarkXCount", s.MultiMarkXCount);
            s.MultiMarkYCount = GetInt(m, "MultiMarkYCount", s.MultiMarkYCount);

            s.ContourOffsetMm = GetDbl(m, "ContourOffsetMm", s.ContourOffsetMm);
            s.ContourRoundCorners = GetBool(m, "ContourRoundCorners", s.ContourRoundCorners);
            s.ClearExistingContour = GetBool(m, "ClearExistingContour", s.ClearExistingContour);

            s.CurveFlatnessMm = GetDbl(m, "CurveFlatnessMm", s.CurveFlatnessMm);
            s.IncludeMarksBounds = GetBool(m, "IncludeMarksBounds", s.IncludeMarksBounds);
            s.AutoCutTraceLayer = GetBool(m, "AutoCutTraceLayer", s.AutoCutTraceLayer);
            s.MarginMm = GetDbl(m, "MarginMm", s.MarginMm);
            s.Rotate90 = GetBool(m, "Rotate90", s.Rotate90);
            s.MirrorX = GetBool(m, "MirrorX", s.MirrorX);
            s.MirrorY = GetBool(m, "MirrorY", s.MirrorY);
            s.OffsetXMm = GetDbl(m, "OffsetXMm", s.OffsetXMm);
            s.OffsetYMm = GetDbl(m, "OffsetYMm", s.OffsetYMm);
            s.CalibOffsetXMm = GetDbl(m, "CalibOffsetXMm", s.CalibOffsetXMm);
            s.CalibOffsetYMm = GetDbl(m, "CalibOffsetYMm", s.CalibOffsetYMm);
            s.CalibScaleXPct = GetDbl(m, "CalibScaleXPct", s.CalibScaleXPct);
            s.CalibScaleYPct = GetDbl(m, "CalibScaleYPct", s.CalibScaleYPct);
            s.EnableBladeOffset = GetBool(m, "EnableBladeOffset", s.EnableBladeOffset);
            s.BladeOffsetMm = GetDbl(m, "BladeOffsetMm", s.BladeOffsetMm);
            s.EnableClosedOvercut = GetBool(m, "EnableClosedOvercut", s.EnableClosedOvercut);
            s.ClosedOvercutMm = GetDbl(m, "ClosedOvercutMm", s.ClosedOvercutMm);
            s.ShowTravelMoves = GetBool(m, "ShowTravelMoves", s.ShowTravelMoves);
            s.IncludeTbHeader = GetBool(m, "IncludeTbHeader", s.IncludeTbHeader);
            s.IncludeSpeedForce = GetBool(m, "IncludeSpeedForce", s.IncludeSpeedForce);
            s.CutSpeed = GetInt(m, "CutSpeed", s.CutSpeed);
            s.CutForce = GetInt(m, "CutForce", s.CutForce);

            s.TransportType = GetStr(m, "TransportType", s.TransportType);
            s.UsbDevicePath = GetStr(m, "UsbDevicePath", s.UsbDevicePath);
            s.ComPort = GetStr(m, "ComPort", s.ComPort);
            s.BaudRate = GetInt(m, "BaudRate", s.BaudRate);
            s.Handshake = GetStr(m, "Handshake", s.Handshake);
            s.TcpIp = GetStr(m, "TcpIp", s.TcpIp);
            s.TcpPort = GetInt(m, "TcpPort", s.TcpPort);
            s.PrinterName = GetStr(m, "PrinterName", s.PrinterName);
            return s;
        }

        public void Save()
        {
            string path = SettingsPath;
            string dir = Path.GetDirectoryName(path);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("[UniversalCut]");
            sb.AppendLine("PreferredProgId=" + (PreferredProgId ?? ""));
            sb.AppendLine("MarkSizeMm=" + F(MarkSizeMm));
            sb.AppendLine("MarkOffsetXMm=" + F(MarkOffsetXMm));
            sb.AppendLine("MarkOffsetYMm=" + F(MarkOffsetYMm));
            sb.AppendLine("MarkThicknessMm=" + F(MarkThicknessMm));
            sb.AppendLine("ClearExistingMarks=" + B(ClearExistingMarks));
            sb.AppendLine("UseMultiMarks=" + B(UseMultiMarks));
            sb.AppendLine("MultiMarkXCount=" + MultiMarkXCount);
            sb.AppendLine("MultiMarkYCount=" + MultiMarkYCount);

            sb.AppendLine("ContourOffsetMm=" + F(ContourOffsetMm));
            sb.AppendLine("ContourRoundCorners=" + B(ContourRoundCorners));
            sb.AppendLine("ClearExistingContour=" + B(ClearExistingContour));

            sb.AppendLine("CurveFlatnessMm=" + F(CurveFlatnessMm));
            sb.AppendLine("IncludeMarksBounds=" + B(IncludeMarksBounds));
            sb.AppendLine("AutoCutTraceLayer=" + B(AutoCutTraceLayer));
            sb.AppendLine("MarginMm=" + F(MarginMm));
            sb.AppendLine("Rotate90=" + B(Rotate90));
            sb.AppendLine("MirrorX=" + B(MirrorX));
            sb.AppendLine("MirrorY=" + B(MirrorY));
            sb.AppendLine("OffsetXMm=" + F(OffsetXMm));
            sb.AppendLine("OffsetYMm=" + F(OffsetYMm));
            sb.AppendLine("CalibOffsetXMm=" + F(CalibOffsetXMm));
            sb.AppendLine("CalibOffsetYMm=" + F(CalibOffsetYMm));
            sb.AppendLine("CalibScaleXPct=" + F(CalibScaleXPct));
            sb.AppendLine("CalibScaleYPct=" + F(CalibScaleYPct));
            sb.AppendLine("EnableBladeOffset=" + B(EnableBladeOffset));
            sb.AppendLine("BladeOffsetMm=" + F(BladeOffsetMm));
            sb.AppendLine("EnableClosedOvercut=" + B(EnableClosedOvercut));
            sb.AppendLine("ClosedOvercutMm=" + F(ClosedOvercutMm));
            sb.AppendLine("ShowTravelMoves=" + B(ShowTravelMoves));
            sb.AppendLine("IncludeTbHeader=" + B(IncludeTbHeader));
            sb.AppendLine("IncludeSpeedForce=" + B(IncludeSpeedForce));
            sb.AppendLine("CutSpeed=" + CutSpeed);
            sb.AppendLine("CutForce=" + CutForce);

            sb.AppendLine("TransportType=" + (TransportType ?? "Usb"));
            sb.AppendLine("UsbDevicePath=" + (UsbDevicePath ?? ""));
            sb.AppendLine("ComPort=" + (ComPort ?? "COM1"));
            sb.AppendLine("BaudRate=" + BaudRate);
            sb.AppendLine("Handshake=" + (Handshake ?? "None"));
            sb.AppendLine("TcpIp=" + (TcpIp ?? "192.168.1.88"));
            sb.AppendLine("TcpPort=" + TcpPort);
            sb.AppendLine("PrinterName=" + (PrinterName ?? ""));

            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        private static string F(double v) { return v.ToString("0.####", CultureInfo.InvariantCulture); }
        private static string B(bool v) { return v ? "1" : "0"; }

        private static string GetStr(Dictionary<string, string> m, string k, string def)
        {
            string v;
            return m.TryGetValue(k, out v) ? v : def;
        }

        private static double GetDbl(Dictionary<string, string> m, string k, double def)
        {
            string v; double d;
            if (m.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
            return def;
        }

        private static int GetInt(Dictionary<string, string> m, string k, int def)
        {
            string v; int n;
            if (m.TryGetValue(k, out v) && int.TryParse(v, out n)) return n;
            return def;
        }

        private static bool GetBool(Dictionary<string, string> m, string k, bool def)
        {
            string v;
            if (!m.TryGetValue(k, out v)) return def;
            v = v.Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes") return true;
            if (v == "0" || v == "false" || v == "no") return false;
            return def;
        }
    }
}
