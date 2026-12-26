using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UniversalCut
{
    public sealed class CorelCandidate
    {
        public string ProgId { get; set; }
        public int MajorVersion { get; set; }
        public bool IsRunning { get; set; }
        public string DisplayName { get; set; }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    public sealed class CorelStatus
    {
        public bool Connected { get; set; }
        public string ProgId { get; set; }
        public string Version { get; set; }
        public string DocumentName { get; set; }
        public int SelectionCount { get; set; }
        public double SelectionWidthMm { get; set; }
        public double SelectionHeightMm { get; set; }
        public bool HasTraceLayer { get; set; }
        public int TraceShapeCount { get; set; }
        public bool HasMarkLayer { get; set; }
        public int MarkShapeCount { get; set; }
        public string Error { get; set; }
    }

    public static class CorelConnector
    {
        public const int CdrMillimeter = 3;
        public const int CdrBottomLeft = 5;
        public const int CdrContourOutside = 1;
        public const int CdrContourCornerRound = 2;
        public const int CdrContourCornerBevel = 0;

        public static string FriendlySuiteName(int major)
        {
            switch (major)
            {
                case 14: return "X4";
                case 15: return "X5";
                case 16: return "X6";
                case 17: return "X7";
                case 18: return "X8";
                case 19: return "2017";
                case 20: return "2018";
                case 21: return "2019";
                case 22: return "2020";
                case 23: return "2021";
                case 24: return "2022/2023";
                case 25: return "2024";
                case 26: return "2025";
                case 27: return "2026";
                default: return major > 0 ? ("v" + major) : "Default";
            }
        }

        public static Dictionary<int, int> GetRunningCorelMajors()
        {
            Dictionary<int, int> running = new Dictionary<int, int>();
            try
            {
                Process[] procs = Process.GetProcessesByName("CorelDRW");
                foreach (Process p in procs)
                {
                    int major = 0;
                    try
                    {
                        major = p.MainModule.FileVersionInfo.FileMajorPart;
                    }
                    catch
                    {
                        try
                        {
                            major = ParseMajorFromWindowTitle(p.MainWindowTitle ?? "");
                        }
                        catch { }
                    }

                    int cur;
                    running.TryGetValue(major, out cur);
                    running[major] = cur + 1;
                }
            }
            catch { }
            return running;
        }

        private static int ParseMajorFromWindowTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return 0;
            if (title.IndexOf("X4", StringComparison.OrdinalIgnoreCase) >= 0) return 14;
            if (title.IndexOf("X5", StringComparison.OrdinalIgnoreCase) >= 0) return 15;
            if (title.IndexOf("X6", StringComparison.OrdinalIgnoreCase) >= 0) return 16;
            if (title.IndexOf("X7", StringComparison.OrdinalIgnoreCase) >= 0) return 17;
            if (title.IndexOf("X8", StringComparison.OrdinalIgnoreCase) >= 0) return 18;
            if (title.IndexOf("2017", StringComparison.OrdinalIgnoreCase) >= 0) return 19;
            if (title.IndexOf("2018", StringComparison.OrdinalIgnoreCase) >= 0) return 20;
            if (title.IndexOf("2019", StringComparison.OrdinalIgnoreCase) >= 0) return 21;
            if (title.IndexOf("2020", StringComparison.OrdinalIgnoreCase) >= 0) return 22;
            if (title.IndexOf("2021", StringComparison.OrdinalIgnoreCase) >= 0) return 23;
            if (title.IndexOf("2022", StringComparison.OrdinalIgnoreCase) >= 0) return 24;
            if (title.IndexOf("2023", StringComparison.OrdinalIgnoreCase) >= 0) return 24;
            if (title.IndexOf("2024", StringComparison.OrdinalIgnoreCase) >= 0) return 25;
            if (title.IndexOf("2025", StringComparison.OrdinalIgnoreCase) >= 0) return 26;
            if (title.IndexOf("2026", StringComparison.OrdinalIgnoreCase) >= 0) return 27;
            return 0;
        }

        public static int ParseMajorFromProgId(string progId)
        {
            if (string.IsNullOrEmpty(progId)) return 0;
            Match m = Regex.Match(progId, @"^CorelDRAW\.Application\.(\d+)$", RegexOptions.IgnoreCase);
            int major;
            if (m.Success && int.TryParse(m.Groups[1].Value, out major))
                return major;
            return 0;
        }

        public static List<CorelCandidate> DiscoverInstalledAndRunning()
        {
            Dictionary<string, CorelCandidate> found = new Dictionary<string, CorelCandidate>(StringComparer.OrdinalIgnoreCase);
            Dictionary<int, int> runningMajors = GetRunningCorelMajors();
            bool anyUnknownRunning = runningMajors.ContainsKey(0);

            try
            {
                string[] subKeys = Registry.ClassesRoot.GetSubKeyNames();
                Regex rx = new Regex(@"^CorelDRAW\.Application\.(\d+)$", RegexOptions.IgnoreCase);
                foreach (string name in subKeys)
                {
                    Match m = rx.Match(name);
                    if (!m.Success) continue;
                    int major;
                    if (!int.TryParse(m.Groups[1].Value, out major)) continue;
                    string progId = "CorelDRAW.Application." + major;
                    if (!found.ContainsKey(progId))
                    {
                        bool isRunning = runningMajors.ContainsKey(major) || IsProgIdInRot(progId);
                        found[progId] = new CorelCandidate
                        {
                            ProgId = progId,
                            MajorVersion = major,
                            IsRunning = isRunning,
                            DisplayName = BuildDisplayName(major, progId, isRunning)
                        };
                    }
                }
            }
            catch { }

            foreach (int major in runningMajors.Keys)
            {
                if (major <= 0) continue;
                string progId = "CorelDRAW.Application." + major;
                if (!found.ContainsKey(progId))
                {
                    found[progId] = new CorelCandidate
                    {
                        ProgId = progId,
                        MajorVersion = major,
                        IsRunning = true,
                        DisplayName = BuildDisplayName(major, progId, true)
                    };
                }
            }

            List<CorelCandidate> list = new List<CorelCandidate>(found.Values);
            foreach (CorelCandidate c in list)
                c.DisplayName = BuildDisplayName(c.MajorVersion, c.ProgId, c.IsRunning);

            list.Sort((a, b) =>
            {
                if (a.IsRunning != b.IsRunning) return a.IsRunning ? -1 : 1;
                return b.MajorVersion.CompareTo(a.MajorVersion);
            });

            if (list.Count == 0 || anyUnknownRunning || IsProgIdInRot("CorelDRAW.Application"))
            {
                bool activeDefault = anyUnknownRunning || IsProgIdInRot("CorelDRAW.Application");
                list.Add(new CorelCandidate
                {
                    ProgId = "CorelDRAW.Application",
                    MajorVersion = 0,
                    IsRunning = activeDefault,
                    DisplayName = activeDefault
                        ? "CorelDRAW (Default) [Running]"
                        : "CorelDRAW (Default ProgID)"
                });
            }

            return list;
        }

        private static string BuildDisplayName(int major, string progId, bool running)
        {
            string label = major > 0
                ? string.Format("CorelDRAW {0} ({1})", FriendlySuiteName(major), progId)
                : progId;
            return running ? label + " [Running]" : label;
        }

        private static bool IsProgIdInRot(string progId)
        {
            try
            {
                object app = Marshal.GetActiveObject(progId);
                if (app != null)
                {
                    Marshal.ReleaseComObject(app);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static dynamic AttachRunning(string preferredProgId, out string connectedProgId)
        {
            connectedProgId = null;
            Dictionary<int, int> runningMajors = GetRunningCorelMajors();

            if (!string.IsNullOrEmpty(preferredProgId))
            {
                int prefMajor = ParseMajorFromProgId(preferredProgId);
                bool procRunning = (prefMajor > 0 && runningMajors.ContainsKey(prefMajor)) ||
                                   (prefMajor == 0 && runningMajors.Count > 0) ||
                                   runningMajors.ContainsKey(0);
                dynamic app = TryAttachExisting(preferredProgId, procRunning);
                if (app != null)
                {
                    connectedProgId = preferredProgId;
                    return app;
                }
            }

            List<CorelCandidate> candidates = DiscoverInstalledAndRunning();
            foreach (CorelCandidate c in candidates)
            {
                if (!c.IsRunning) continue;
                dynamic app = TryAttachExisting(c.ProgId, true);
                if (app != null)
                {
                    connectedProgId = c.ProgId;
                    return app;
                }
            }

            dynamic defApp = TryAttachExisting("CorelDRAW.Application", runningMajors.Count > 0);
            if (defApp != null)
            {
                connectedProgId = "CorelDRAW.Application";
                return defApp;
            }

            return null;
        }

        private static dynamic TryAttachExisting(string progId, bool allowClassFactory)
        {
            try
            {
                dynamic rotApp = Marshal.GetActiveObject(progId);
                if (rotApp != null) return rotApp;
            }
            catch { }

            // Many CorelDRAW versions (including X7 64-bit) skip ROT registration and
            // instead attach to the running process via the COM class factory.
            if (!allowClassFactory) return null;

            try
            {
                Type t = Type.GetTypeFromProgID(progId, false);
                if (t == null) return null;
                return Activator.CreateInstance(t);
            }
            catch
            {
                return null;
            }
        }

        public static string ResolveExecutablePath(string progId)
        {
            if (string.IsNullOrEmpty(progId))
            {
                List<CorelCandidate> list = DiscoverInstalledAndRunning();
                progId = list.Count > 0 ? list[0].ProgId : "CorelDRAW.Application";
            }

            try
            {
                using (RegistryKey pk = Registry.ClassesRoot.OpenSubKey(progId + @"\CLSID"))
                {
                    if (pk == null) return null;
                    string clsid = Convert.ToString(pk.GetValue(""));
                    if (string.IsNullOrEmpty(clsid)) return null;

                    using (RegistryKey lk = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid + @"\LocalServer32"))
                    {
                        if (lk == null) return null;
                        string raw = Convert.ToString(lk.GetValue("")).Trim();
                        if (string.IsNullOrEmpty(raw)) return null;

                        if (raw.StartsWith("\""))
                        {
                            int endQ = raw.IndexOf('"', 1);
                            if (endQ > 1) return raw.Substring(1, endQ - 1);
                        }
                        int sw = raw.IndexOf(" /", StringComparison.OrdinalIgnoreCase);
                        if (sw > 0) raw = raw.Substring(0, sw).Trim();
                        return raw.Trim('"');
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static dynamic LaunchInstance(string progId)
        {
            // Preferred: launch CorelDRW.exe directly from LocalServer32 so we never hit
            // RPC_S_SERVER_UNAVAILABLE (0x800706BA) while CorelDRAW's splash/RPC server boots.
            string exePath = ResolveExecutablePath(progId);
            if (!string.IsNullOrEmpty(exePath) && System.IO.File.Exists(exePath))
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exePath),
                    UseShellExecute = true
                };
                Process.Start(psi);
                return null;
            }

            // Fallback: COM activation with brief retry for Visible property
            if (string.IsNullOrEmpty(progId))
            {
                List<CorelCandidate> list = DiscoverInstalledAndRunning();
                progId = list.Count > 0 ? list[0].ProgId : "CorelDRAW.Application";
            }

            Type t = Type.GetTypeFromProgID(progId, true);
            dynamic app = Activator.CreateInstance(t);
            try { app.Visible = true; } catch { }
            return app;
        }

        public static CorelStatus ProbeStatus(string preferredProgId)
        {
            CorelStatus st = new CorelStatus();
            string progId;
            dynamic app = null;
            try
            {
                app = AttachRunning(preferredProgId, out progId);
                if (app == null)
                {
                    st.Connected = false;
                    st.Error = string.IsNullOrEmpty(preferredProgId)
                        ? "No running CorelDRAW instance found."
                        : "Selected CorelDRAW (" + preferredProgId + ") is not running.";
                    return st;
                }

                st.Connected = true;
                st.ProgId = progId;
                st.Version = SafeGetString(() => Convert.ToString(app.Version));

                dynamic doc = null;
                try { doc = app.ActiveDocument; } catch { }
                if (doc == null)
                {
                    st.DocumentName = "(no open document)";
                    return st;
                }

                st.DocumentName = SafeGetString(() => Convert.ToString(doc.Name));

                int savedUnit = CdrMillimeter;
                int savedRef = CdrBottomLeft;
                bool unitChanged = false, refChanged = false;
                try
                {
                    savedUnit = Convert.ToInt32(doc.Unit);
                    savedRef = Convert.ToInt32(doc.ReferencePoint);
                    if (savedUnit != CdrMillimeter) { doc.Unit = CdrMillimeter; unitChanged = true; }
                    if (savedRef != CdrBottomLeft) { doc.ReferencePoint = CdrBottomLeft; refChanged = true; }

                    dynamic sel = doc.Selection;
                    if (sel != null)
                    {
                        int count = Convert.ToInt32(sel.Shapes.Count);
                        st.SelectionCount = count;
                        if (count > 0)
                        {
                            st.SelectionWidthMm = Convert.ToDouble(sel.SizeWidth);
                            st.SelectionHeightMm = Convert.ToDouble(sel.SizeHeight);
                        }
                    }

                    dynamic traceLayer = FindLayer(doc.ActivePage, "TraceLayer");
                    if (traceLayer != null)
                    {
                        st.HasTraceLayer = true;
                        st.TraceShapeCount = Convert.ToInt32(traceLayer.Shapes.Count);
                    }

                    dynamic markLayer = FindLayer(doc.ActivePage, "MarkLayer");
                    if (markLayer != null)
                    {
                        st.HasMarkLayer = true;
                        st.MarkShapeCount = Convert.ToInt32(markLayer.Shapes.Count);
                    }
                }
                finally
                {
                    if (unitChanged) { try { doc.Unit = savedUnit; } catch { } }
                    if (refChanged) { try { doc.ReferencePoint = savedRef; } catch { } }
                }
            }
            catch (Exception ex)
            {
                st.Connected = false;
                st.Error = ex.Message;
            }
            finally
            {
                SafeRelease(app);
            }
            return st;
        }

        public static dynamic FindLayer(dynamic page, string name)
        {
            if (page == null) return null;
            try
            {
                int count = Convert.ToInt32(page.Layers.Count);
                for (int i = 1; i <= count; i++)
                {
                    dynamic lyr = page.Layers.Item(i);
                    string lname = Convert.ToString(lyr.Name);
                    if (string.Equals(lname, name, StringComparison.OrdinalIgnoreCase))
                        return lyr;
                }
            }
            catch { }
            return null;
        }

        public static dynamic GetOrCreateLayer(dynamic page, string name)
        {
            dynamic lyr = FindLayer(page, name);
            return lyr != null ? lyr : page.CreateLayer(name);
        }

        public static void SafeRelease(object comObj)
        {
            if (comObj == null) return;
            try
            {
                if (Marshal.IsComObject(comObj))
                    Marshal.ReleaseComObject(comObj);
            }
            catch { }
        }

        private static string SafeGetString(Func<string> getter)
        {
            try { return getter() ?? ""; }
            catch { return ""; }
        }
    }
}
