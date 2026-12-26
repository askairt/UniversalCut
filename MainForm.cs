using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace UniversalCut
{
    public sealed class MainForm : Form
    {
        private AppSettings _settings;
        private List<CorelCandidate> _candidates = new List<CorelCandidate>();
        private CutJob _rawJob;
        private ProcessedJob _processed;
        private CancellationTokenSource _sendCts;
        private bool _suppressPreview;

        // Connection UI
        private Panel _statusDot;
        private Label _lblStatus;
        private Label _lblDocInfo;
        private ComboBox _cmbVersion;
        private Button _btnRefreshCdr;
        private Button _btnLaunchCdr;

        // Preview & Log
        private PreviewControl _preview;
        private Label _lblJobStats;
        private TextBox _txtLog;

        // Marks / Contour UI
        private NumericUpDown _numMarkSize, _numMarkOx, _numMarkOy, _numMarkThick;
        private CheckBox _chkClearMarks, _chkMultiMarks;
        private NumericUpDown _numMultiX, _numMultiY;
        private NumericUpDown _numContourOffset;
        private CheckBox _chkContourRound, _chkClearContour;

        // Cut & Blade UI
        private CheckBox _chkRotate90, _chkMirrorX, _chkMirrorY;
        private CheckBox _chkIncludeMarksBounds, _chkAutoTraceLayer, _chkShowTravel;
        private CheckBox _chkBladeOffset, _chkClosedOvercut, _chkTbHeader, _chkSpeedForce;
        private NumericUpDown _numOffX, _numOffY, _numMargin, _numFlatness;
        private NumericUpDown _numCalibOffX, _numCalibOffY, _numCalibScaleX, _numCalibScaleY;
        private NumericUpDown _numCalcTarget, _numCalcActual;
        private NumericUpDown _numBladeOffset, _numClosedOvercut, _numSpeed, _numForce;

        // Transport UI
        private RadioButton _rbUsb, _rbSerial, _rbTcp, _rbPrinter;
        private ComboBox _cmbUsb, _cmbComPort, _cmbBaud, _cmbHandshake, _cmbPrinter;
        private List<UsbDeviceInfo> _usbDevices = new List<UsbDeviceInfo>();
        private TextBox _txtTcpIp;
        private NumericUpDown _numTcpPort;
        private Button _btnSend, _btnCancel;
        private ProgressBar _progress;
        private System.Windows.Forms.Timer _launchPollTimer;
        private int _launchPollTicks;

        private static readonly Color HeaderBg = Color.FromArgb(18, 24, 33);
        private static readonly Color SurfaceBg = Color.FromArgb(241, 245, 249);
        private static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
        private static readonly Color AccentTeal = Color.FromArgb(13, 148, 136);
        private static readonly Color AccentAmber = Color.FromArgb(217, 119, 6);
        private static readonly Color AccentGreen = Color.FromArgb(22, 163, 74);
        private static readonly Color AccentRed = Color.FromArgb(220, 38, 38);

        public MainForm()
        {
            _settings = AppSettings.Load();
            _suppressPreview = true;
            InitializeUi();
            ApplySettingsToUi();
            RefreshPortsAndPrinters();
            RefreshVersionsAndStatus();
            _suppressPreview = false;
        }

        private void InitializeUi()
        {
            Text = "UniversalCut \u2014 CorelDRAW Cut & Plot Studio";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(940, 660);
            ClientSize = new Size(980, 660);
            BackColor = SurfaceBg;
            Font = new Font("Segoe UI", 9f);

            // Header bar
            Panel header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = HeaderBg };
            Label lblTitle = new Label
            {
                Text = "UniversalCut",
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 14f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 8)
            };
            Label lblSub = new Label
            {
                Text = "Standalone Cut & Plot Studio  \u2022  CorelDRAW X4\u20132026+  \u2022  PLT / SVG  \u2022  No KX-CutTools required",
                ForeColor = Color.FromArgb(165, 185, 210),
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = true,
                Location = new Point(17, 34)
            };
            header.Controls.Add(lblTitle);
            header.Controls.Add(lblSub);
            Controls.Add(header);

            // Main split container using explicit layout on Resize for rock-solid WinForms look
            Panel body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            Controls.Add(body);
            body.BringToFront();

            // Left column (Preview + stats + log)
            Panel leftCol = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 0) };
            // Right column (Fixed width controls)
            Panel rightCol = new Panel { Dock = DockStyle.Right, Width = 472 };

            body.Controls.Add(leftCol);
            body.Controls.Add(rightCol);

            // --- Left column contents ---
            _preview = new PreviewControl { Dock = DockStyle.Fill };
            _lblJobStats = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 26,
                Text = "No job loaded",
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(51, 65, 85),
                Font = new Font("Segoe UI", 8.5f)
            };
            _txtLog = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 112,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White,
                Font = new Font("Consolas", 8.25f)
            };
            Label lblLog = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 20,
                Text = "Activity Log",
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Segoe UI Semibold", 8.25f, FontStyle.Bold),
                TextAlign = ContentAlignment.BottomLeft
            };

            leftCol.Controls.Add(_preview);
            leftCol.Controls.Add(_lblJobStats);
            leftCol.Controls.Add(lblLog);
            leftCol.Controls.Add(_txtLog);

            // --- Right column: CorelDRAW Connection ---
            GroupBox grpConn = new GroupBox
            {
                Text = "CorelDRAW Connection",
                Dock = DockStyle.Top,
                Height = 96,
                BackColor = Color.White
            };
            _statusDot = new Panel { Location = new Point(12, 24), Size = new Size(11, 11), BackColor = AccentRed };
            _lblStatus = new Label
            {
                Text = "Checking CorelDRAW...",
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Location = new Point(29, 20),
                Size = new Size(430, 18)
            };
            _lblDocInfo = new Label
            {
                Text = "Doc: -  |  Sel: -",
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Segoe UI", 8.25f),
                Location = new Point(29, 39),
                Size = new Size(430, 16)
            };
            _cmbVersion = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(12, 62),
                Size = new Size(286, 24)
            };
            _cmbVersion.SelectedIndexChanged += (s, e) => OnVersionChanged();
            _btnRefreshCdr = MakeButton("Refresh", 306, 61, 74, 26, Color.FromArgb(51, 65, 85));
            _btnRefreshCdr.Click += (s, e) => RefreshVersionsAndStatus();
            _btnLaunchCdr = MakeButton("Launch", 386, 61, 74, 26, AccentBlue);
            _btnLaunchCdr.Click += (s, e) => OnLaunchCorel();
            grpConn.Controls.AddRange(new Control[] { _statusDot, _lblStatus, _lblDocInfo, _cmbVersion, _btnRefreshCdr, _btnLaunchCdr });

            // --- Right column: Output action footer ---
            Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 92, Padding = new Padding(0, 8, 0, 0) };
            _progress = new ProgressBar { Location = new Point(0, 10), Size = new Size(470, 18), Minimum = 0, Maximum = 100 };
            _btnSend = MakeButton("Send to Plotter", 0, 36, 224, 42, AccentGreen);
            _btnSend.Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold);
            _btnSend.Click += (s, e) => OnSendToPlotter();
            _btnCancel = MakeButton("Cancel", 232, 36, 86, 42, Color.FromArgb(100, 116, 139));
            _btnCancel.Enabled = false;
            _btnCancel.Click += (s, e) => { if (_sendCts != null) _sendCts.Cancel(); };
            Button btnSavePlt = MakeButton("Save .PLT...", 326, 36, 144, 42, Color.FromArgb(51, 65, 85));
            btnSavePlt.Click += (s, e) => OnSavePlt();
            footer.Controls.AddRange(new Control[] { _progress, _btnSend, _btnCancel, btnSavePlt });

            // --- Right column: Tabs ---
            TabControl tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(BuildSourceTab());
            tabs.TabPages.Add(BuildCutTab());
            tabs.TabPages.Add(BuildCalibrationTab());
            tabs.TabPages.Add(BuildMarksTab());
            tabs.TabPages.Add(BuildOutputTab());

            Panel tabWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };
            tabWrap.Controls.Add(tabs);

            rightCol.Controls.Add(tabWrap);
            rightCol.Controls.Add(grpConn);
            rightCol.Controls.Add(footer);

            FormClosing += (s, e) =>
            {
                if (_launchPollTimer != null) { _launchPollTimer.Stop(); _launchPollTimer.Dispose(); _launchPollTimer = null; }
                if (_sendCts != null) _sendCts.Cancel();
                try { SyncUiToSettings().Save(); } catch { }
            };
        }

        private TabPage BuildSourceTab()
        {
            TabPage page = new TabPage("Source & Corel");
            page.BackColor = Color.White;

            Label lblCdr = new Label
            {
                Text = "CorelDRAW Print-and-Cut Workflow",
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Location = new Point(14, 14),
                AutoSize = true
            };

            Button bContour = MakeButton("1. Trace Contour (TraceLayer)", 14, 40, 210, 38, AccentTeal);
            bContour.Click += (s, e) => RunCorelAction(() => CorelCutTools.TraceContour(SyncUiToSettings()));

            Button bMarks = MakeButton("2. Add Marks (MarkLayer)", 234, 40, 210, 38, AccentBlue);
            bMarks.Click += (s, e) => RunCorelAction(() => CorelCutTools.AddMarks(SyncUiToSettings()));

            Button bLoadContour = MakeButton("3. Load Contour into Preview", 14, 88, 210, 38, AccentAmber);
            bLoadContour.Click += (s, e) => OnLoadFromCorel(true);

            Button bLoadSel = MakeButton("Load Selection Directly", 234, 88, 210, 38, AccentRed);
            bLoadSel.Click += (s, e) => OnLoadFromCorel(false);

            Label lblFile = new Label
            {
                Text = "Universal File Import (Affinity / Inkscape / Illustrator / CorelDRAW)",
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Location = new Point(14, 144),
                AutoSize = true
            };

            Button bOpenFile = MakeButton("Open .PLT / .HPGL / .SVG File...", 14, 170, 430, 38, Color.FromArgb(30, 41, 59));
            bOpenFile.Click += (s, e) => OnOpenVectorFile();

            Label lblClean = new Label
            {
                Text = "Layer Cleanup (current CorelDRAW page)",
                Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold),
                Location = new Point(14, 228),
                AutoSize = true
            };

            Button bDelTrace = MakeButton("Delete TraceLayer", 14, 254, 210, 32, Color.FromArgb(100, 116, 139));
            bDelTrace.Click += (s, e) => RunCorelAction(() => CorelCutTools.DeleteLayer(SyncUiToSettings(), "TraceLayer"));

            Button bDelMarks = MakeButton("Delete MarkLayer", 234, 254, 210, 32, Color.FromArgb(100, 116, 139));
            bDelMarks.Click += (s, e) => RunCorelAction(() => CorelCutTools.DeleteLayer(SyncUiToSettings(), "MarkLayer"));

            Label lblNote = new Label
            {
                Text = "Tip: Every CorelDRAW action supports single-step Ctrl+Z undo.\n" +
                       "For Affinity, export SVG (curves converted) and open it above.",
                ForeColor = Color.FromArgb(100, 116, 139),
                Location = new Point(14, 304),
                Size = new Size(430, 40)
            };

            page.Controls.AddRange(new Control[]
            {
                lblCdr, bContour, bMarks, bLoadContour, bLoadSel,
                lblFile, bOpenFile, lblClean, bDelTrace, bDelMarks, lblNote
            });
            return page;
        }

        private TabPage BuildCutTab()
        {
            TabPage page = new TabPage("Cut & Blade");
            page.BackColor = Color.White;

            _chkRotate90 = new CheckBox { Text = "Rotate 90\u00b0", Location = new Point(14, 16), AutoSize = true };
            _chkMirrorX = new CheckBox { Text = "Mirror X (HTV)", Location = new Point(126, 16), AutoSize = true };
            _chkMirrorY = new CheckBox { Text = "Mirror Y", Location = new Point(256, 16), AutoSize = true };
            _chkShowTravel = new CheckBox { Text = "Travel lines", Location = new Point(346, 16), AutoSize = true };

            _chkAutoTraceLayer = new CheckBox { Text = "Contour mode uses TraceLayer automatically", Location = new Point(14, 46), Size = new Size(430, 20) };
            _chkIncludeMarksBounds = new CheckBox { Text = "Include MarkLayer bounds when loading Contour", Location = new Point(14, 70), Size = new Size(430, 20) };

            Label lOffX = new Label { Text = "Origin offset X (mm):", Location = new Point(14, 106), AutoSize = true };
            _numOffX = MakeNum(146, 103, 72, 2, -200m, 500m, 0.5m);
            Label lOffY = new Label { Text = "Y (mm):", Location = new Point(248, 106), AutoSize = true };
            _numOffY = MakeNum(302, 103, 72, 2, -200m, 500m, 0.5m);

            Label lMar = new Label { Text = "Job margin (mm):", Location = new Point(14, 138), AutoSize = true };
            _numMargin = MakeNum(146, 135, 72, 1, 0m, 50m, 0.5m);
            Label lFlat = new Label { Text = "Flatness (mm):", Location = new Point(248, 138), AutoSize = true };
            _numFlatness = MakeNum(346, 135, 72, 2, 0.01m, 0.50m, 0.01m);

            _chkBladeOffset = new CheckBox { Text = "Drag-knife blade offset (mm):", Location = new Point(14, 178), AutoSize = true };
            _numBladeOffset = MakeNum(232, 175, 72, 2, 0.05m, 1.50m, 0.05m);

            _chkClosedOvercut = new CheckBox { Text = "Closed-path overcut (mm):", Location = new Point(14, 210), AutoSize = true };
            _numClosedOvercut = MakeNum(232, 207, 72, 2, 0.05m, 3.00m, 0.05m);

            _chkSpeedForce = new CheckBox { Text = "Send HPGL VS/FS (speed / force):", Location = new Point(14, 246), AutoSize = true };
            _numSpeed = MakeNum(232, 243, 62, 0, 1m, 100m, 1m);
            _numForce = MakeNum(304, 243, 62, 0, 1m, 500m, 5m);

            _chkTbHeader = new CheckBox { Text = "Laser Mark Scan (Jinka TB25,W,H;CT1; before cut)", Location = new Point(14, 282), Size = new Size(430, 22) };

            EventHandler onChange = (s, e) =>
            {
                if (_suppressPreview) return;
                SyncUiToSettings();
                RebuildPreview();
            };

            CheckBox[] chks = { _chkRotate90, _chkMirrorX, _chkMirrorY, _chkShowTravel, _chkBladeOffset, _chkClosedOvercut, _chkSpeedForce, _chkTbHeader };
            foreach (CheckBox c in chks) c.CheckedChanged += onChange;
            NumericUpDown[] nums = { _numOffX, _numOffY, _numMargin, _numBladeOffset, _numClosedOvercut, _numSpeed, _numForce };
            foreach (NumericUpDown n in nums) n.ValueChanged += onChange;

            page.Controls.AddRange(new Control[]
            {
                _chkRotate90, _chkMirrorX, _chkMirrorY, _chkShowTravel,
                _chkAutoTraceLayer, _chkIncludeMarksBounds,
                lOffX, _numOffX, lOffY, _numOffY,
                lMar, _numMargin, lFlat, _numFlatness,
                _chkBladeOffset, _numBladeOffset,
                _chkClosedOvercut, _numClosedOvercut,
                _chkSpeedForce, _numSpeed, _numForce,
                _chkTbHeader
            });
            return page;
        }

        private TabPage BuildCalibrationTab()
        {
            TabPage page = new TabPage("Calibration");
            page.BackColor = Color.White;

            GroupBox gOff = new GroupBox
            {
                Text = "Laser-to-Blade Offset (nudges cut relative to marks)",
                Location = new Point(12, 10),
                Size = new Size(436, 74)
            };
            Label lox = new Label { Text = "Offset X (mm):", Location = new Point(14, 30), AutoSize = true };
            _numCalibOffX = MakeNum(116, 27, 82, 2, -20m, 20m, 0.1m);
            Label loy = new Label { Text = "Offset Y (mm):", Location = new Point(226, 30), AutoSize = true };
            _numCalibOffY = MakeNum(326, 27, 82, 2, -20m, 20m, 0.1m);
            gOff.Controls.AddRange(new Control[] { lox, _numCalibOffX, loy, _numCalibOffY });

            GroupBox gSc = new GroupBox
            {
                Text = "Axis Scale Correction (fixes wider/narrower drift across sheet)",
                Location = new Point(12, 92),
                Size = new Size(436, 134)
            };
            Label lsx = new Label { Text = "Scale X (%):", Location = new Point(14, 28), AutoSize = true };
            _numCalibScaleX = MakeNum(116, 25, 82, 3, 80m, 120m, 0.05m);
            Label lsy = new Label { Text = "Scale Y (%):", Location = new Point(226, 28), AutoSize = true };
            _numCalibScaleY = MakeNum(326, 25, 82, 3, 80m, 120m, 0.05m);

            Label lCalc = new Label
            {
                Text = "Auto-Calc from ruler measurement:",
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font("Segoe UI", 8.25f),
                Location = new Point(14, 62),
                AutoSize = true
            };
            Label lTgt = new Label { Text = "Target (mm):", Location = new Point(14, 88), AutoSize = true };
            _numCalcTarget = MakeNum(98, 85, 68, 1, 10m, 2000m, 1m);
            _numCalcTarget.Value = 100m;
            Label lAct = new Label { Text = "Actual (mm):", Location = new Point(176, 88), AutoSize = true };
            _numCalcActual = MakeNum(256, 85, 68, 1, 10m, 2000m, 0.5m);
            _numCalcActual.Value = 100m;

            Button btnCalcX = MakeButton("Fit X", 332, 84, 44, 26, AccentBlue);
            btnCalcX.Click += (s, e) => ApplyMeasuredScale(true);
            Button btnCalcY = MakeButton("Fit Y", 381, 84, 44, 26, AccentTeal);
            btnCalcY.Click += (s, e) => ApplyMeasuredScale(false);

            gSc.Controls.AddRange(new Control[] { lsx, _numCalibScaleX, lsy, _numCalibScaleY, lCalc, lTgt, _numCalcTarget, lAct, _numCalcActual, btnCalcX, btnCalcY });

            Label lblHint = new Label
            {
                Text = "Plotter X = across carriage  \u2022  Plotter Y = paper feed direction\n" +
                       "TB25 mark span stays locked to MarkLayer; calibration adjusts only cut paths.",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.25f),
                Location = new Point(14, 236),
                Size = new Size(432, 34)
            };

            Button btnCalibCut = MakeButton("Cut 100\u00d7100 mm Calib Frame", 12, 280, 214, 34, AccentTeal);
            btnCalibCut.Click += (s, e) => OnSendCalibrationFrame();

            Button btnReset = MakeButton("Reset Calibration", 236, 280, 112, 34, Color.FromArgb(100, 116, 139));
            btnReset.Click += (s, e) =>
            {
                _suppressPreview = true;
                _numCalibOffX.Value = 0m;
                _numCalibOffY.Value = 0m;
                _numCalibScaleX.Value = 100m;
                _numCalibScaleY.Value = 100m;
                _suppressPreview = false;
                SyncUiToSettings().Save();
                RebuildPreview();
                Log("Calibration reset to 0 mm offset / 100.000% scale.");
            };

            Button btnSaveCal = MakeButton("Save", 356, 280, 92, 34, AccentBlue);
            btnSaveCal.Click += (s, e) => { SyncUiToSettings().Save(); Log("Calibration saved."); };

            EventHandler onCalibChange = (s, e) =>
            {
                if (_suppressPreview) return;
                SyncUiToSettings();
                RebuildPreview();
            };
            _numCalibOffX.ValueChanged += onCalibChange;
            _numCalibOffY.ValueChanged += onCalibChange;
            _numCalibScaleX.ValueChanged += onCalibChange;
            _numCalibScaleY.ValueChanged += onCalibChange;

            page.Controls.AddRange(new Control[] { gOff, gSc, lblHint, btnCalibCut, btnReset, btnSaveCal });
            return page;
        }

        private void ApplyMeasuredScale(bool axisX)
        {
            decimal target = _numCalcTarget.Value;
            decimal actual = _numCalcActual.Value;
            if (actual <= 0m) return;
            NumericUpDown box = axisX ? _numCalibScaleX : _numCalibScaleY;
            decimal next = box.Value * (target / actual);
            next = ClampDec((double)next, box);
            box.Value = Math.Round(next, 3);
            SyncUiToSettings().Save();
            Log(string.Format("Calibration Scale {0} set to {1:0.000}% (target {2:0.0} / actual {3:0.0} mm).",
                axisX ? "X" : "Y", box.Value, target, actual));
        }

        private void OnSendCalibrationFrame()
        {
            CutJob frame = new CutJob { SourceName = "Calibration Frame 100mm" };
            CutPath sq = new CutPath { Closed = true };
            sq.Points.Add(new PointD(0, 0));
            sq.Points.Add(new PointD(100, 0));
            sq.Points.Add(new PointD(100, 100));
            sq.Points.Add(new PointD(0, 100));
            sq.Points.Add(new PointD(0, 0));
            frame.Paths.Add(sq);
            // Small diagonal notch near (0,0) to identify origin corner
            CutPath notch = new CutPath();
            notch.Points.Add(new PointD(0, 12));
            notch.Points.Add(new PointD(12, 0));
            frame.Paths.Add(notch);

            _rawJob = frame;
            SyncUiToSettings();
            bool prevTb = _settings.IncludeTbHeader;
            _settings.IncludeTbHeader = false; // No registration marks required
            RebuildPreview();
            _settings.IncludeTbHeader = prevTb;
            OnSendToPlotter();
        }

        private TabPage BuildMarksTab()
        {
            TabPage page = new TabPage("Marks & Contour");
            page.BackColor = Color.White;

            GroupBox gM = new GroupBox { Text = "Registration Marks (MarkLayer)", Location = new Point(12, 12), Size = new Size(436, 174) };
            Label l1 = new Label { Text = "Arm length (mm):", Location = new Point(14, 28), AutoSize = true };
            _numMarkSize = MakeNum(138, 25, 72, 1, 2m, 30m, 0.5m);
            Label l2 = new Label { Text = "Stroke (mm):", Location = new Point(238, 28), AutoSize = true };
            _numMarkThick = MakeNum(332, 25, 72, 2, 0.5m, 5m, 0.1m);

            Label l3 = new Label { Text = "Offset X (mm):", Location = new Point(14, 62), AutoSize = true };
            _numMarkOx = MakeNum(138, 59, 72, 1, 0m, 50m, 0.5m);
            Label l4 = new Label { Text = "Offset Y (mm):", Location = new Point(238, 62), AutoSize = true };
            _numMarkOy = MakeNum(332, 59, 72, 1, 0m, 50m, 0.5m);

            _chkClearMarks = new CheckBox { Text = "Replace existing marks on MarkLayer", Location = new Point(14, 98), Size = new Size(340, 20) };
            _chkMultiMarks = new CheckBox { Text = "Multi T-marks:", Location = new Point(14, 128), AutoSize = true };
            Label lx = new Label { Text = "X:", Location = new Point(132, 130), AutoSize = true };
            _numMultiX = MakeNum(152, 126, 48, 0, 2m, 10m, 1m);
            Label ly = new Label { Text = "Y:", Location = new Point(216, 130), AutoSize = true };
            _numMultiY = MakeNum(236, 126, 48, 0, 2m, 10m, 1m);
            _chkMultiMarks.CheckedChanged += (s, e) => { _numMultiX.Enabled = _chkMultiMarks.Checked; _numMultiY.Enabled = _chkMultiMarks.Checked; };

            gM.Controls.AddRange(new Control[] { l1, _numMarkSize, l2, _numMarkThick, l3, _numMarkOx, l4, _numMarkOy, _chkClearMarks, _chkMultiMarks, lx, _numMultiX, ly, _numMultiY });

            GroupBox gC = new GroupBox { Text = "Contour Offset (TraceLayer)", Location = new Point(12, 198), Size = new Size(436, 120) };
            Label lc1 = new Label { Text = "Outside offset (mm):", Location = new Point(14, 30), AutoSize = true };
            _numContourOffset = MakeNum(154, 27, 82, 2, 0m, 50m, 0.25m);
            _chkContourRound = new CheckBox { Text = "Round corners (recommended for decals)", Location = new Point(14, 62), Size = new Size(360, 20) };
            _chkClearContour = new CheckBox { Text = "Replace existing contour on TraceLayer", Location = new Point(14, 88), Size = new Size(360, 20) };
            gC.Controls.AddRange(new Control[] { lc1, _numContourOffset, _chkContourRound, _chkClearContour });

            page.Controls.Add(gM);
            page.Controls.Add(gC);
            return page;
        }

        private TabPage BuildOutputTab()
        {
            TabPage page = new TabPage("Plotter Output");
            page.BackColor = Color.White;

            _rbUsb = new RadioButton { Text = "Direct USB Plotter (USBPRINT / Jinka / STM32)", Location = new Point(14, 12), Size = new Size(310, 22), Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold) };
            _cmbUsb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(32, 36), Size = new Size(302, 24) };
            Button btnRefreshPorts = MakeButton("Refresh", 344, 35, 100, 26, Color.FromArgb(51, 65, 85));
            btnRefreshPorts.Click += (s, e) => RefreshPortsAndPrinters();

            _rbSerial = new RadioButton { Text = "Serial / Virtual COM Port", Location = new Point(14, 74), Size = new Size(220, 22), Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold) };
            Label lp = new Label { Text = "Port:", Location = new Point(32, 102), AutoSize = true };
            _cmbComPort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Location = new Point(76, 98), Size = new Size(100, 24) };
            Label lb = new Label { Text = "Baud:", Location = new Point(186, 102), AutoSize = true };
            _cmbBaud = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(228, 98), Size = new Size(88, 24) };
            _cmbBaud.Items.AddRange(new object[] { "9600", "19200", "38400", "57600", "115200" });
            Label lh = new Label { Text = "Flow:", Location = new Point(32, 132), AutoSize = true };
            _cmbHandshake = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(76, 128), Size = new Size(140, 24) };
            _cmbHandshake.Items.AddRange(new object[] { "None", "RequestToSend", "XOnXOff" });

            _rbTcp = new RadioButton { Text = "TCP/IP Network Plotter (Raw Socket)", Location = new Point(14, 166), Size = new Size(280, 22), Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold) };
            Label lip = new Label { Text = "Host/IP:", Location = new Point(32, 194), AutoSize = true };
            _txtTcpIp = new TextBox { Location = new Point(92, 191), Size = new Size(180, 24) };
            Label lpt = new Label { Text = "Port:", Location = new Point(286, 194), AutoSize = true };
            _numTcpPort = MakeNum(326, 191, 76, 0, 1m, 65535m, 1m);

            _rbPrinter = new RadioButton { Text = "Windows Printer / Plotter Queue (RAW HPGL)", Location = new Point(14, 228), Size = new Size(340, 22), Font = new Font("Segoe UI Semibold", 9f, FontStyle.Bold) };
            _cmbPrinter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(32, 254), Size = new Size(302, 24) };

            Button btnTest = MakeButton("Send Test Square (20 mm)", 14, 298, 208, 34, AccentTeal);
            btnTest.Click += (s, e) => OnSendTestSquare();
            Button btnSaveCfg = MakeButton("Save Settings", 236, 298, 208, 34, AccentBlue);
            btnSaveCfg.Click += (s, e) => { SyncUiToSettings().Save(); Log("Settings saved."); };

            page.Controls.AddRange(new Control[]
            {
                _rbUsb, _cmbUsb, btnRefreshPorts,
                _rbSerial, lp, _cmbComPort, lb, _cmbBaud, lh, _cmbHandshake,
                _rbTcp, lip, _txtTcpIp, lpt, _numTcpPort,
                _rbPrinter, _cmbPrinter,
                btnTest, btnSaveCfg
            });
            return page;
        }

        private void ApplySettingsToUi()
        {
            _numMarkSize.Value = ClampDec(_settings.MarkSizeMm, _numMarkSize);
            _numMarkOx.Value = ClampDec(_settings.MarkOffsetXMm, _numMarkOx);
            _numMarkOy.Value = ClampDec(_settings.MarkOffsetYMm, _numMarkOy);
            _numMarkThick.Value = ClampDec(_settings.MarkThicknessMm, _numMarkThick);
            _chkClearMarks.Checked = _settings.ClearExistingMarks;
            _chkMultiMarks.Checked = _settings.UseMultiMarks;
            _numMultiX.Value = ClampDec(_settings.MultiMarkXCount, _numMultiX);
            _numMultiY.Value = ClampDec(_settings.MultiMarkYCount, _numMultiY);
            _numMultiX.Enabled = _chkMultiMarks.Checked;
            _numMultiY.Enabled = _chkMultiMarks.Checked;

            _numContourOffset.Value = ClampDec(_settings.ContourOffsetMm, _numContourOffset);
            _chkContourRound.Checked = _settings.ContourRoundCorners;
            _chkClearContour.Checked = _settings.ClearExistingContour;

            _chkRotate90.Checked = _settings.Rotate90;
            _chkMirrorX.Checked = _settings.MirrorX;
            _chkMirrorY.Checked = _settings.MirrorY;
            _chkShowTravel.Checked = _settings.ShowTravelMoves;
            _chkAutoTraceLayer.Checked = _settings.AutoCutTraceLayer;
            _chkIncludeMarksBounds.Checked = _settings.IncludeMarksBounds;
            _numOffX.Value = ClampDec(_settings.OffsetXMm, _numOffX);
            _numOffY.Value = ClampDec(_settings.OffsetYMm, _numOffY);
            _numCalibOffX.Value = ClampDec(_settings.CalibOffsetXMm, _numCalibOffX);
            _numCalibOffY.Value = ClampDec(_settings.CalibOffsetYMm, _numCalibOffY);
            _numCalibScaleX.Value = ClampDec(_settings.CalibScaleXPct, _numCalibScaleX);
            _numCalibScaleY.Value = ClampDec(_settings.CalibScaleYPct, _numCalibScaleY);
            _numMargin.Value = ClampDec(_settings.MarginMm, _numMargin);
            _numFlatness.Value = ClampDec(_settings.CurveFlatnessMm, _numFlatness);
            _chkBladeOffset.Checked = _settings.EnableBladeOffset;
            _numBladeOffset.Value = ClampDec(_settings.BladeOffsetMm, _numBladeOffset);
            _chkClosedOvercut.Checked = _settings.EnableClosedOvercut;
            _numClosedOvercut.Value = ClampDec(_settings.ClosedOvercutMm, _numClosedOvercut);
            _chkSpeedForce.Checked = _settings.IncludeSpeedForce;
            _numSpeed.Value = ClampDec(_settings.CutSpeed, _numSpeed);
            _numForce.Value = ClampDec(_settings.CutForce, _numForce);
            _chkTbHeader.Checked = _settings.IncludeTbHeader;

            string tt = (_settings.TransportType ?? "Usb").ToLowerInvariant();
            _rbUsb.Checked = (tt == "usb");
            _rbSerial.Checked = (tt == "serial");
            _rbTcp.Checked = (tt == "tcp");
            _rbPrinter.Checked = (tt == "printer");
            if (!_rbUsb.Checked && !_rbSerial.Checked && !_rbTcp.Checked && !_rbPrinter.Checked) _rbUsb.Checked = true;

            _cmbBaud.SelectedItem = _settings.BaudRate.ToString();
            if (_cmbBaud.SelectedIndex < 0) _cmbBaud.SelectedItem = "38400";
            _cmbHandshake.SelectedItem = _settings.Handshake;
            if (_cmbHandshake.SelectedIndex < 0) _cmbHandshake.SelectedIndex = 0;
            _txtTcpIp.Text = _settings.TcpIp;
            _numTcpPort.Value = ClampDec(_settings.TcpPort, _numTcpPort);
        }

        private AppSettings SyncUiToSettings()
        {
            _settings.MarkSizeMm = (double)_numMarkSize.Value;
            _settings.MarkOffsetXMm = (double)_numMarkOx.Value;
            _settings.MarkOffsetYMm = (double)_numMarkOy.Value;
            _settings.MarkThicknessMm = (double)_numMarkThick.Value;
            _settings.ClearExistingMarks = _chkClearMarks.Checked;
            _settings.UseMultiMarks = _chkMultiMarks.Checked;
            _settings.MultiMarkXCount = (int)_numMultiX.Value;
            _settings.MultiMarkYCount = (int)_numMultiY.Value;

            _settings.ContourOffsetMm = (double)_numContourOffset.Value;
            _settings.ContourRoundCorners = _chkContourRound.Checked;
            _settings.ClearExistingContour = _chkClearContour.Checked;

            _settings.Rotate90 = _chkRotate90.Checked;
            _settings.MirrorX = _chkMirrorX.Checked;
            _settings.MirrorY = _chkMirrorY.Checked;
            _settings.ShowTravelMoves = _chkShowTravel.Checked;
            _settings.AutoCutTraceLayer = _chkAutoTraceLayer.Checked;
            _settings.IncludeMarksBounds = _chkIncludeMarksBounds.Checked;
            _settings.OffsetXMm = (double)_numOffX.Value;
            _settings.OffsetYMm = (double)_numOffY.Value;
            _settings.CalibOffsetXMm = (double)_numCalibOffX.Value;
            _settings.CalibOffsetYMm = (double)_numCalibOffY.Value;
            _settings.CalibScaleXPct = (double)_numCalibScaleX.Value;
            _settings.CalibScaleYPct = (double)_numCalibScaleY.Value;
            _settings.MarginMm = (double)_numMargin.Value;
            _settings.CurveFlatnessMm = (double)_numFlatness.Value;
            _settings.EnableBladeOffset = _chkBladeOffset.Checked;
            _settings.BladeOffsetMm = (double)_numBladeOffset.Value;
            _settings.EnableClosedOvercut = _chkClosedOvercut.Checked;
            _settings.ClosedOvercutMm = (double)_numClosedOvercut.Value;
            _settings.IncludeSpeedForce = _chkSpeedForce.Checked;
            _settings.CutSpeed = (int)_numSpeed.Value;
            _settings.CutForce = (int)_numForce.Value;
            _settings.IncludeTbHeader = _chkTbHeader.Checked;

            _settings.TransportType = _rbUsb.Checked ? "Usb" : (_rbTcp.Checked ? "Tcp" : (_rbPrinter.Checked ? "Printer" : "Serial"));
            UsbDeviceInfo selUsb = _cmbUsb.SelectedItem as UsbDeviceInfo;
            _settings.UsbDevicePath = selUsb != null ? selUsb.DevicePath : "";
            _settings.ComPort = (_cmbComPort.Text ?? "").Trim();
            int baud;
            if (int.TryParse(Convert.ToString(_cmbBaud.SelectedItem), out baud)) _settings.BaudRate = baud;
            _settings.Handshake = Convert.ToString(_cmbHandshake.SelectedItem) ?? "None";
            _settings.TcpIp = _txtTcpIp.Text.Trim();
            _settings.TcpPort = (int)_numTcpPort.Value;
            _settings.PrinterName = Convert.ToString(_cmbPrinter.SelectedItem) ?? "";
            return _settings;
        }

        private void RefreshPortsAndPrinters()
        {
            string prevUsb = _settings.UsbDevicePath;
            UsbDeviceInfo curUsb = _cmbUsb.SelectedItem as UsbDeviceInfo;
            if (curUsb != null) prevUsb = curUsb.DevicePath;

            _usbDevices = PlotterTransport.ListUsbPlotters();
            _cmbUsb.Items.Clear();
            int selUsbIdx = -1;
            for (int i = 0; i < _usbDevices.Count; i++)
            {
                _cmbUsb.Items.Add(_usbDevices[i]);
                if (!string.IsNullOrEmpty(prevUsb) &&
                    string.Equals(_usbDevices[i].DevicePath, prevUsb, StringComparison.OrdinalIgnoreCase))
                    selUsbIdx = i;
            }
            if (selUsbIdx >= 0) _cmbUsb.SelectedIndex = selUsbIdx;
            else if (_usbDevices.Count > 0) _cmbUsb.SelectedIndex = 0;

            string prevCom = string.IsNullOrEmpty(_cmbComPort.Text) ? _settings.ComPort : _cmbComPort.Text;
            _cmbComPort.Items.Clear();
            foreach (string p in PlotterTransport.ListComPorts()) _cmbComPort.Items.Add(p);
            _cmbComPort.Text = prevCom;

            string prevPrn = Convert.ToString(_cmbPrinter.SelectedItem);
            if (string.IsNullOrEmpty(prevPrn)) prevPrn = _settings.PrinterName;
            _cmbPrinter.Items.Clear();
            foreach (string p in PlotterTransport.ListPrinters()) _cmbPrinter.Items.Add(p);
            if (!string.IsNullOrEmpty(prevPrn) && _cmbPrinter.Items.Contains(prevPrn))
                _cmbPrinter.SelectedItem = prevPrn;
            else if (_cmbPrinter.Items.Count > 0)
                _cmbPrinter.SelectedIndex = 0;
        }

        private void RefreshVersionsAndStatus()
        {
            _candidates = CorelConnector.DiscoverInstalledAndRunning();
            _cmbVersion.BeginUpdate();
            _cmbVersion.Items.Clear();
            _cmbVersion.Items.Add("Auto-Detect (newest running)");
            int sel = 0;
            for (int i = 0; i < _candidates.Count; i++)
            {
                _cmbVersion.Items.Add(_candidates[i]);
                if (!string.IsNullOrEmpty(_settings.PreferredProgId) &&
                    string.Equals(_candidates[i].ProgId, _settings.PreferredProgId, StringComparison.OrdinalIgnoreCase))
                    sel = i + 1;
            }
            _cmbVersion.SelectedIndex = sel;
            _cmbVersion.EndUpdate();
            ProbeStatus();
        }

        private void OnVersionChanged()
        {
            if (_cmbVersion.SelectedIndex <= 0) _settings.PreferredProgId = "";
            else
            {
                CorelCandidate c = _cmbVersion.SelectedItem as CorelCandidate;
                _settings.PreferredProgId = c != null ? c.ProgId : "";
            }
            ProbeStatus();
        }

        private void ProbeStatus()
        {
            CorelStatus st = CorelConnector.ProbeStatus(_settings.PreferredProgId);
            if (st.Connected)
            {
                string ver = st.Version ?? "";
                if (!ver.StartsWith("Version", StringComparison.OrdinalIgnoreCase) && ver.Length > 0)
                    ver = "v" + ver;
                _statusDot.BackColor = AccentGreen;
                _lblStatus.Text = string.Format("Connected: {0}{1}", st.ProgId, ver.Length > 0 ? " (" + ver + ")" : "");
                _lblDocInfo.Text = string.Format("Doc: {0}  |  Sel: {1} ({2:0.0}\u00d7{3:0.0} mm)  |  Trace: {4}  |  Marks: {5}",
                    st.DocumentName, st.SelectionCount, st.SelectionWidthMm, st.SelectionHeightMm,
                    st.HasTraceLayer ? st.TraceShapeCount.ToString() : "-",
                    st.HasMarkLayer ? st.MarkShapeCount.ToString() : "-");
            }
            else
            {
                _statusDot.BackColor = AccentRed;
                _lblStatus.Text = "Not connected to CorelDRAW (file import still available)";
                _lblDocInfo.Text = st.Error ?? "";
            }
        }

        private void OnLaunchCorel()
        {
            try
            {
                string exe = CorelConnector.ResolveExecutablePath(_settings.PreferredProgId);
                Log("Launching CorelDRAW" + (!string.IsNullOrEmpty(exe) ? (" (" + Path.GetFileName(exe) + ")") : "") + "...");
                dynamic app = CorelConnector.LaunchInstance(_settings.PreferredProgId);
                CorelConnector.SafeRelease(app);

                // Poll gently until CorelDRAW finishes initializing its window & COM server
                if (_launchPollTimer != null) { _launchPollTimer.Stop(); _launchPollTimer.Dispose(); }
                _launchPollTicks = 0;
                _launchPollTimer = new System.Windows.Forms.Timer { Interval = 2000 };
                _launchPollTimer.Tick += (s, e) =>
                {
                    _launchPollTicks++;
                    CorelStatus st = CorelConnector.ProbeStatus(_settings.PreferredProgId);
                    if (st.Connected)
                    {
                        _launchPollTimer.Stop();
                        _launchPollTimer.Dispose();
                        _launchPollTimer = null;
                        RefreshVersionsAndStatus();
                        Log("Connected to " + st.ProgId + ".");
                    }
                    else if (_launchPollTicks >= 20)
                    {
                        _launchPollTimer.Stop();
                        _launchPollTimer.Dispose();
                        _launchPollTimer = null;
                        Log("CorelDRAW is still starting up — click Refresh once it finishes loading.");
                    }
                };
                _launchPollTimer.Start();
            }
            catch (Exception ex) { ShowError("Could not launch CorelDRAW: " + ex.Message); }
        }

        private void OnLoadFromCorel(bool contourMode)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                AppSettings s = SyncUiToSettings();
                _rawJob = CorelCutTools.LoadFromCorel(s, contourMode);
                RebuildPreview();
                Log(string.Format("Loaded {0}: {1} paths, {2:0.1} x {3:0.1} mm.",
                    _rawJob.SourceName, _processed.Paths.Count, _processed.WidthMm, _processed.HeightMm));
                ProbeStatus();
            }
            catch (Exception ex) { ShowError(ex.Message); }
            finally { Cursor = Cursors.Default; }
        }

        private void OnOpenVectorFile()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = "Vector Cut Files (*.plt;*.hpgl;*.svg)|*.plt;*.hpgl;*.svg|HPGL Plotter (*.plt;*.hpgl)|*.plt;*.hpgl|SVG (*.svg)|*.svg";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    AppSettings s = SyncUiToSettings();
                    _rawJob = FileImporters.LoadFile(dlg.FileName, s.CurveFlatnessMm);
                    RebuildPreview();
                    Log(string.Format("Imported {0}: {1} paths, {2:0.1} x {3:0.1} mm.",
                        _rawJob.SourceName, _processed.Paths.Count, _processed.WidthMm, _processed.HeightMm));
                }
                catch (Exception ex) { ShowError(ex.Message); }
            }
        }

        private void RebuildPreview()
        {
            if (_rawJob == null || _rawJob.Paths.Count == 0)
            {
                _processed = null;
                _preview.SetJob(null, true);
                _lblJobStats.Text = "No job loaded";
                return;
            }
            _processed = CutProcessor.Process(_rawJob, _settings);
            _preview.SetJob(_processed, _settings.ShowTravelMoves);
            _lblJobStats.Text = string.Format(
                "{0}  |  {1:0.1} \u00d7 {2:0.1} mm  |  {3} paths ({4} pts)  |  Cut: {5:0.2} m  |  Travel: {6:0.2} m  |  HPGL: {7:N0} B",
                _rawJob.SourceName, _processed.WidthMm, _processed.HeightMm,
                _processed.Paths.Count, _processed.PointCount,
                _processed.CutLengthMm / 1000.0, _processed.TravelLengthMm / 1000.0,
                _processed.Hpgl.Length);
        }

        private void OnSavePlt()
        {
            try
            {
                if (_processed == null)
                {
                    if (_rawJob == null) throw new InvalidOperationException("Load paths first before saving a .PLT file.");
                    RebuildPreview();
                }
                using (SaveFileDialog dlg = new SaveFileDialog())
                {
                    dlg.Filter = "HPGL Plotter File (*.plt)|*.plt";
                    dlg.FileName = "cutjob.plt";
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    File.WriteAllText(dlg.FileName, _processed.Hpgl, Encoding.ASCII);
                    Log(string.Format("Saved {0} ({1:N0} bytes).", dlg.FileName, _processed.Hpgl.Length));
                }
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }

        private void OnSendTestSquare()
        {
            CutJob test = new CutJob { SourceName = "Test Square 20mm" };
            CutPath sq = new CutPath { Closed = true };
            sq.Points.Add(new PointD(0, 0));
            sq.Points.Add(new PointD(20, 0));
            sq.Points.Add(new PointD(20, 20));
            sq.Points.Add(new PointD(0, 20));
            sq.Points.Add(new PointD(0, 0));
            test.Paths.Add(sq);
            _rawJob = test;
            SyncUiToSettings();
            bool prevTb = _settings.IncludeTbHeader;
            _settings.IncludeTbHeader = false; // No registration marks for test square
            RebuildPreview();
            _settings.IncludeTbHeader = prevTb;
            OnSendToPlotter();
        }

        private void OnSendToPlotter()
        {
            if (_processed == null)
            {
                ShowError("Load paths from CorelDRAW or open a .PLT / .SVG file first.");
                return;
            }
            AppSettings s = SyncUiToSettings();
            s.Save();

            string hpgl = _processed.Hpgl;
            string targetDesc = s.TransportType == "Usb"
                ? (string.IsNullOrEmpty(s.UsbDevicePath) ? "USB plotter" : Convert.ToString(_cmbUsb.SelectedItem))
                : (s.TransportType == "Tcp"
                    ? (s.TcpIp + ":" + s.TcpPort)
                    : (s.TransportType == "Printer" ? s.PrinterName : (s.ComPort + " @ " + s.BaudRate)));

            _sendCts = new CancellationTokenSource();
            CancellationToken ct = _sendCts.Token;
            _btnSend.Enabled = false;
            _btnCancel.Enabled = true;
            _progress.Value = 0;
            Log(string.Format("Sending {0:N0} bytes to {1}...", hpgl.Length, targetDesc));

            Task.Run(() =>
            {
                try
                {
                    PlotterTransport.Send(s, hpgl, pct =>
                    {
                        if (!IsDisposed)
                            BeginInvoke((Action)(() => _progress.Value = Math.Max(0, Math.Min(100, pct))));
                    }, ct);

                    if (!IsDisposed)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _progress.Value = 100;
                            Log("Send complete.");
                        }));
                    }
                }
                catch (OperationCanceledException)
                {
                    if (!IsDisposed) BeginInvoke((Action)(() => Log("Send cancelled.")));
                }
                catch (Exception ex)
                {
                    if (!IsDisposed) BeginInvoke((Action)(() => ShowError("Send failed: " + ex.Message)));
                }
                finally
                {
                    if (!IsDisposed)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            _btnSend.Enabled = true;
                            _btnCancel.Enabled = false;
                            if (_sendCts != null) { _sendCts.Dispose(); _sendCts = null; }
                        }));
                    }
                }
            });
        }

        private void RunCorelAction(Func<string> action)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                string msg = action();
                Log(msg);
                ProbeStatus();
            }
            catch (Exception ex) { ShowError(ex.Message); }
            finally { Cursor = Cursors.Default; }
        }

        private void ShowError(string msg)
        {
            Log("ERROR: " + msg);
            MessageBox.Show(this, msg, "UniversalCut", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void Log(string msg)
        {
            string line = string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg);
            if (_txtLog.TextLength > 0) _txtLog.AppendText("\r\n");
            _txtLog.AppendText(line);
        }

        private static Button MakeButton(string text, int x, int y, int w, int h, Color bg)
        {
            Button b = new Button
            {
                Text = text, Location = new Point(x, y), Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = Color.White, Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private static NumericUpDown MakeNum(int x, int y, int w, int dec, decimal min, decimal max, decimal inc)
        {
            return new NumericUpDown
            {
                Location = new Point(x, y), Size = new Size(w, 24),
                DecimalPlaces = dec, Minimum = min, Maximum = max, Increment = inc
            };
        }

        private static decimal ClampDec(double val, NumericUpDown num)
        {
            decimal d = (decimal)val;
            if (d < num.Minimum) return num.Minimum;
            if (d > num.Maximum) return num.Maximum;
            return d;
        }
    }
}
