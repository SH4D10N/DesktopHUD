using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

public enum AlertLevel {
    Normal = 0,
    Warning = 1,
    Critical = 2,
    Idle = 3
}

public class TelemetrySegment {
    public string Text;
    public AlertLevel Level;
    public TelemetrySegment(string text, AlertLevel level) {
        Text = text;
        Level = level;
    }
}

public class ColoredLine {
    public string Text;
    public AlertLevel Level;
    public ColoredLine(string text, AlertLevel level) {
        Text = text;
        Level = level;
    }
}

public class DarkMenuRenderer : ToolStripProfessionalRenderer {
    public DarkMenuRenderer() : base(new DarkColorTable()) { }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {
        e.TextColor = e.Item.Selected ? Color.FromArgb(0, 255, 65) : Color.FromArgb(230, 230, 230);
        base.OnRenderItemText(e);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) {
        e.ArrowColor = Color.FromArgb(0, 255, 65);
        base.OnRenderArrow(e);
    }
}

public class DarkColorTable : ProfessionalColorTable {
    Color bg = Color.FromArgb(24, 24, 24);
    Color sel = Color.FromArgb(42, 42, 42);
    Color border = Color.FromArgb(55, 55, 55);
    public override Color ToolStripDropDownBackground { get { return bg; } }
    public override Color ImageMarginGradientBegin { get { return bg; } }
    public override Color ImageMarginGradientMiddle { get { return bg; } }
    public override Color ImageMarginGradientEnd { get { return bg; } }
    public override Color MenuBorder { get { return border; } }
    public override Color MenuItemBorder { get { return border; } }
    public override Color MenuItemSelected { get { return sel; } }
    public override Color MenuItemSelectedGradientBegin { get { return sel; } }
    public override Color MenuItemSelectedGradientEnd { get { return sel; } }
    public override Color SeparatorDark { get { return border; } }
    public override Color SeparatorLight { get { return border; } }
    public override Color CheckBackground { get { return Color.FromArgb(0, 90, 30); } }
    public override Color CheckSelectedBackground { get { return Color.FromArgb(0, 120, 40); } }
}

public static class HardwareMonitor {
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    struct nvmlUtilization_t {
        public uint gpu;
        public uint memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct nvmlMemory_t {
        public ulong total;
        public ulong free;
        public ulong used;
    }

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    static extern int nvmlInit();

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    static extern int nvmlDeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out nvmlUtilization_t utilization);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out nvmlMemory_t memory);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

    public static int LastCpu, LastRam, LastGpu, LastTemp;
    static PerformanceCounter cpuCounter;
    static Dictionary<string, PerformanceCounter> diskCounters = new Dictionary<string, PerformanceCounter>(StringComparer.OrdinalIgnoreCase);
    static IntPtr gpuDevice = IntPtr.Zero;
    static bool nvmlReady = false;

    static HardwareMonitor() {
        try {
            cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
            cpuCounter.NextValue();
        } catch { }

        try {
            if (nvmlInit() == 0 && nvmlDeviceGetHandleByIndex(0, out gpuDevice) == 0) {
                nvmlReady = true;
            }
        } catch { }
    }

    static int GetDriveLoadPct(string driveLetterColon) {
        try {
            PerformanceCounter pc;
            if (!diskCounters.TryGetValue(driveLetterColon, out pc)) {
                pc = new PerformanceCounter("LogicalDisk", "% Disk Time", driveLetterColon);
                pc.NextValue();
                diskCounters[driveLetterColon] = pc;
                return 0;
            }
            int val = (int)Math.Round(pc.NextValue());
            return Math.Max(0, Math.Min(100, val));
        } catch {
            return -1;
        }
    }

    public static List<TelemetrySegment> GetTelemetrySegments(IEnumerable<string> configuredDrives) {
        var list = new List<TelemetrySegment>();
        LastGpu = 0; LastTemp = 0;

        // 1. CPU (Warn >= 80%, Crit >= 95%)
        int cpuPct = 0;
        try { if (cpuCounter != null) cpuPct = (int)Math.Round(cpuCounter.NextValue()); } catch { }
        LastCpu = cpuPct;
        AlertLevel cpuLvl = cpuPct >= 95 ? AlertLevel.Critical : (cpuPct >= 80 ? AlertLevel.Warning : AlertLevel.Normal);
        list.Add(new TelemetrySegment(string.Format("CPU: {0}%", cpuPct), cpuLvl));
        list.Add(new TelemetrySegment(" | ", AlertLevel.Normal));

        // 2. RAM % (Warn >= 80%, Crit >= 92%)
        int ramPct = 0;
        try {
            MEMORYSTATUSEX mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref mem)) {
                ramPct = (int)mem.dwMemoryLoad;
            }
        } catch { }
        LastRam = ramPct;
        AlertLevel ramLvl = ramPct >= 92 ? AlertLevel.Critical : (ramPct >= 80 ? AlertLevel.Warning : AlertLevel.Normal);
        list.Add(new TelemetrySegment(string.Format("RAM: {0}%", ramPct), ramLvl));
        list.Add(new TelemetrySegment(" | ", AlertLevel.Normal));

        // 3. GPU & VRAM % (NVIDIA only: Temp Warn >= 76C, Crit >= 83C; Load Warn >= 85%, Crit >= 98%; VRAM Warn >= 80%, Crit >= 92%)
        if (nvmlReady && gpuDevice != IntPtr.Zero) {
            try {
                nvmlUtilization_t util;
                nvmlMemory_t vram;
                uint temp = 0;
                int r1 = nvmlDeviceGetUtilizationRates(gpuDevice, out util);
                int r2 = nvmlDeviceGetMemoryInfo(gpuDevice, out vram);
                nvmlDeviceGetTemperature(gpuDevice, 0, out temp);

                if (r1 == 0 && r2 == 0) {
                    LastGpu = (int)util.gpu; LastTemp = (int)temp;
                    int vramPct = (vram.total > 0) ? (int)Math.Round((vram.used * 100.0) / vram.total) : 0;

                    AlertLevel gpuLvl = (temp >= 83 || util.gpu >= 98) ? AlertLevel.Critical : ((temp >= 76 || util.gpu >= 85) ? AlertLevel.Warning : AlertLevel.Normal);
                    AlertLevel vramLvl = vramPct >= 92 ? AlertLevel.Critical : (vramPct >= 80 ? AlertLevel.Warning : AlertLevel.Normal);

                    list.Add(new TelemetrySegment(string.Format("GPU: {0}% {1}°C", util.gpu, temp), gpuLvl));
                    list.Add(new TelemetrySegment(" | ", AlertLevel.Normal));
                    list.Add(new TelemetrySegment(string.Format("VRAM: {0}%", vramPct), vramLvl));
                } else {
                    list.Add(new TelemetrySegment("GPU: N/A", AlertLevel.Normal));
                }
            } catch {
                list.Add(new TelemetrySegment("GPU: N/A", AlertLevel.Normal));
            }
        } else {
            list.Add(new TelemetrySegment("GPU: N/A", AlertLevel.Normal));
        }

        // 4. Watched Drives Load % (Warn >= 80%, Crit >= 95%)
        var driveSegs = new List<TelemetrySegment>();
        if (configuredDrives != null) {
            var seenLetters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in configuredDrives) {
                if (string.IsNullOrWhiteSpace(d)) continue;
                string letter = char.ToUpper(d.Trim()[0]) + ":";
                if (!seenLetters.Add(letter)) continue;

                int dPct = GetDriveLoadPct(letter);
                if (dPct >= 0) {
                    if (driveSegs.Count > 0) driveSegs.Add(new TelemetrySegment(" ", AlertLevel.Normal));
                    AlertLevel dLvl = dPct >= 95 ? AlertLevel.Critical : (dPct >= 80 ? AlertLevel.Warning : AlertLevel.Normal);
                    driveSegs.Add(new TelemetrySegment(string.Format("{0} {1}%", letter, dPct), dLvl));
                }
            }
        }

        if (driveSegs.Count > 0) {
            list.Add(new TelemetrySegment(" | ", AlertLevel.Normal));
            list.AddRange(driveSegs);
        }

        return list;
    }
}

// A plain black, click-through window that sits directly behind the HUD.
// Its translucency is just Form.Opacity, so the HUD text itself stays 100% crisp.
public class BackdropForm : Form {
    const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    public BackdropForm() {
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.StartPosition = FormStartPosition.Manual;
        this.BackColor = Color.Black;
        this.Opacity = 0;
    }

    protected override bool ShowWithoutActivation {
        get { return true; }
    }

    protected override CreateParams CreateParams {
        get {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }
}

public class DesktopHUD : Form {
    static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

    [DllImport("user32.dll", SetLastError = true)]
    static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
    const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    static readonly string[] PaletteHex = new[] {
        "#00FF41", // Matrix Green
        "#00E5FF", // Cyber Cyan
        "#FFB300", // Amber Gold
        "#F0F0F0", // Ghost White
        "#FF3B30", // Crimson Red
        "#D500F9"  // Neon Purple
    };

    NotifyIcon trayIcon;
    ToolStripMenuItem miStats, miRadar, miMatrix, miFilterActive, miSmartColors, miCycleColors, miPinTop, miPause;

    // Configurable settings (saved to hud-settings.ini next to the exe)
    string corner = "TopLeft";
    float hudScale = 1.0f;
    bool showStats = true, showRadar = true, showMatrix = true, filterEnabled = true, smartColors = true, pinOnTop = false, isPaused = false;
    bool isHidden = false;   // window hidden, monitoring keeps running
    bool cycleColors = false;
    int cycleSeconds = 20;
    int cycleIndex = 0;

    // ---- Optional dark backdrop behind the HUD ----
    bool backdropOn = false, backdropHoverClear = true;
    int backdropPct = 30;
    BackdropForm backdropForm;
    Timer backdropTimer;
    double backdropCur = 0;
    ToolStripMenuItem miBackdrop;
    int backdropContentW = 0, backdropMeasureTick = 0;

    // ---- Hidden Matrix AFK mode (Settings -> double-click the "HUD Size" label) ----
    bool isAfkMode = false;
    Timer afkTimer;
    Random afkRng = new Random();
    int[] rainDrops;
    int[] rainGlyphs;
    const int RainCell = 18;
    const string MatrixChars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ\uFF66\uFF67\uFF68\uFF69\uFF6A\uFF6B\uFF6C\uFF6D\uFF6E\uFF6F\uFF71\uFF72\uFF73\uFF74\uFF75\uFF76\uFF77\uFF78\uFF79\uFF7A\uFF7B\uFF7C\uFF7D\uFF7E\uFF7F\uFF80\uFF81\uFF82\uFF83\uFF84\uFF85\uFF86\uFF87\uFF88\uFF89\uFF8A\uFF8B\uFF8C\uFF8D\uFF8E\uFF8F\uFF90\uFF91\uFF92\uFF93\uFF94\uFF95\uFF96\uFF97\uFF98\uFF99\uFF9A\uFF9B\uFF9C\uFF9D";
    Bitmap[] glyphHead, glyphMid, glyphTail;   // pre-rendered characters (fast to draw)
    Bitmap hudCache;                           // HUD box rendered once per second, not per frame
    int hudCacheTick = 0;

    string radarTitle = "NET-RADAR";
    string matrixTitle = "MINI-MATRIX STREAM";
    string textHex = "#00FF41";
    string fontName = "Lucida Console";
    string iconPath = Path.Combine(BaseDir, "hud.ico");
    string ignoreKeywords = "nvtopps, nvAppTimestamps, BraveSoftware, Prefetch, ff02::";
    string watchedDrives = @"C:\, D:\";
    int maxRadarLines = 12;
    int maxMatrixLines = 14;
    int maxLineChars = 86;

    List<TelemetrySegment> telemetrySegments = new List<TelemetrySegment>();
    List<TelemetrySegment> radarHeaderSegments = new List<TelemetrySegment>();
    List<ColoredLine> radarLines = new List<ColoredLine>();
    Queue<ColoredLine> matrixQueue = new Queue<ColoredLine>();
    object lockObj = new object();

    Dictionary<string, FileSystemWatcher> activeDriveWatchers = new Dictionary<string, FileSystemWatcher>(StringComparer.OrdinalIgnoreCase);
    ManagementEventWatcher procStartWatcher, procStopWatcher;
    Timer refreshTimer, driveCheckTimer, colorCycleTimer;

    HashSet<string> seenIPs = new HashSet<string>();
    HashSet<string> seenToday = new HashSet<string>();
HashSet<string> seenBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    long lastSecRecId = 0;
    int blockCount = 0, alertCount = 0;

    long prevBytesRecv = -1, prevBytesSent = -1;
    DateTime prevNetSampleTime = DateTime.MinValue;

    string cfgPath = Path.Combine(BaseDir, "hud-settings.ini");
    string ipLogPath = Path.Combine(BaseDir, "Net-Radar-IPs.log");
    string alertLogPath = Path.Combine(BaseDir, "Matrix-Alerts.log");

    // ---- New item notice (top level of user folder, AppData and ProgramData) ----
    string newLogPath = Path.Combine(BaseDir, "New-Items.log");
    HashSet<string> logged;
    int newItemCount = 0;
    string reviewedPath = Path.Combine(BaseDir, "last-reviewed.txt");

    int CountSince(string pattern) {
        int n = 0;
        try {
            string since = File.Exists(reviewedPath) ? File.ReadAllText(reviewedPath).Trim() : "";
            foreach (var file in Directory.GetFiles(BaseDir, pattern))
                n += File.ReadAllLines(file).Count(l => l.Length > 20 && string.CompareOrdinal(l.Substring(1, 19), since) > 0);
        } catch { }
        return n;
    }
    Timer newItemTimer;
    readonly object newLock = new object();

    protected override bool ShowWithoutActivation {
        get { return true; }
    }

    protected override CreateParams CreateParams {
        get {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public DesktopHUD() {

        LoadSettings();

        this.StartPosition = FormStartPosition.Manual;
        this.FormBorderStyle = FormBorderStyle.None;
        this.ShowInTaskbar = false;
        this.BackColor = Color.FromArgb(1, 1, 1);
        this.TransparencyKey = Color.FromArgb(1, 1, 1);
        this.DoubleBuffered = true;

        if (File.Exists(ipLogPath)) {
            foreach (var line in File.ReadAllLines(ipLogPath)) {
                var m = Regex.Match(line, @"^\[[^\]]+\]\s+(.+):\d+\s*$");
                if (m.Success) seenIPs.Add(m.Groups[1].Value);
            }
        }
        alertCount = CountSince("Matrix-Alerts*.log");

        SetupTray();
        StartProcessWatchers();
        SyncDriveWatchers();

        newItemTimer = new Timer { Interval = 10000 };
        newItemTimer.Tick += (s, e) => NewItemTick();
        newItemTimer.Start();

        refreshTimer = new Timer { Interval = 1500 };
        refreshTimer.Tick += (s, e) => {
            if (!isPaused) {
                UpdateData();
                if (!isHidden || isAfkMode) {
                    UpdateWindowBoundsAndPosition();
                    this.Invalidate();
                }
            }
        };
        refreshTimer.Start();

        driveCheckTimer = new Timer { Interval = 5000 };
        driveCheckTimer.Tick += (s, e) => { if (!isPaused) SyncDriveWatchers(); };
        driveCheckTimer.Start();

        colorCycleTimer = new Timer { Interval = Math.Max(2, cycleSeconds) * 1000 };
        colorCycleTimer.Tick += (s, e) => {
            if (!isPaused && cycleColors) {
                cycleIndex = (cycleIndex + 1) % PaletteHex.Length;
                textHex = PaletteHex[cycleIndex];
                this.Invalidate();
            }
        };
        colorCycleTimer.Enabled = cycleColors;

        backdropTimer = new Timer { Interval = 60 };
        backdropTimer.Tick += (s, e) => UpdateBackdrop();
        if (backdropOn) backdropTimer.Start();

        UpdateData();
        UpdateWindowBoundsAndPosition();
    }

    int CalculateContentHeight(float dpi) {
        float y = 2f * hudScale * dpi;
        bool hasAny = false;

        lock (lockObj) {
            if (showStats && telemetrySegments.Count > 0) {
                y += 22f * hudScale * dpi;
                hasAny = true;
            }
            if (showRadar && radarLines.Count > 0) {
                y += radarLines.Count * 16f * hudScale * dpi;
                if (showMatrix && matrixQueue.Count > 0) y += 10f * hudScale * dpi;
                hasAny = true;
            }
            if (showMatrix && matrixQueue.Count > 0) {
                y += 16f * hudScale * dpi;
                y += matrixQueue.Count * 14f * hudScale * dpi;
                hasAny = true;
            }
        }

        if (!hasAny) y += 24f * hudScale * dpi;
        return (int)Math.Ceiling(y + 6f * hudScale * dpi);
    }

    void UpdateWindowBoundsAndPosition() {
        if (isAfkMode) return;
        float dpi = 1.0f;
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) { dpi = g.DpiX / 96f; }

        int effectiveChars = (maxLineChars <= 0) ? 180 : Math.Max(86, maxLineChars);
        int baseWidth = 920 + Math.Max(0, (effectiveChars - 86) * 8);
        var area = Screen.PrimaryScreen.WorkingArea;
        int pad = 16;

        int targetW = Math.Min(area.Width - pad * 2, (int)(baseWidth * hudScale * dpi));
        int targetH = Math.Min(area.Height - pad * 2, CalculateContentHeight(dpi));

        Point targetLoc;
        if (corner == "TopRight") targetLoc = new Point(area.Right - targetW - pad, area.Top + pad);
        else if (corner == "BottomLeft") targetLoc = new Point(area.Left + pad, area.Bottom - targetH - pad);
        else if (corner == "BottomRight") targetLoc = new Point(area.Right - targetW - pad, area.Bottom - targetH - pad);
        else targetLoc = new Point(area.Left + pad, area.Top + pad);

        if (this.Width != targetW || this.Height != targetH || this.Location != targetLoc) {
            this.Bounds = new Rectangle(targetLoc.X, targetLoc.Y, targetW, targetH);
        }
    }

    void LoadSettings() {
        if (!File.Exists(cfgPath)) { SaveSettings(); return; }
        foreach (var line in File.ReadAllLines(cfgPath)) {
            int idx = line.IndexOf('=');
            if (idx <= 0) continue;
            string k = line.Substring(0, idx).Trim();
            string v = line.Substring(idx + 1).Trim();
            int n;
            if (k == "Corner") corner = v;
            else if (k == "ShowStats") showStats = (v == "True");
            else if (k == "ShowRadar") showRadar = (v == "True");
            else if (k == "ShowMatrix") showMatrix = (v == "True");
            else if (k == "PinOnTop") pinOnTop = (v == "True");
            else if (k == "BackdropOn") backdropOn = (v == "True");
            else if (k == "BackdropHoverClear") backdropHoverClear = (v == "True");
            else if (k == "BackdropPct" && int.TryParse(v, out n)) backdropPct = Math.Max(5, Math.Min(90, n));
            else if (k == "FilterEnabled") filterEnabled = (v == "True");
            else if (k == "SmartColors") smartColors = (v == "True");
            else if (k == "CycleColors") cycleColors = (v == "True");
            else if (k == "CycleSeconds" && int.TryParse(v, out n)) cycleSeconds = Math.Max(2, Math.Min(3600, n));
            else if (k == "RadarTitle") radarTitle = v;
            else if (k == "MatrixTitle") matrixTitle = v;
            else if (k == "TextHex") textHex = v;
            else if (k == "FontName") fontName = v;
            else if (k == "IconPath") iconPath = v;
            else if (k == "IgnoreKeywords") ignoreKeywords = v;
            else if (k == "WatchedDrives") watchedDrives = v;
            else if (k == "MaxRadarLines" && int.TryParse(v, out n)) maxRadarLines = Math.Max(3, Math.Min(35, n));
            else if (k == "MaxMatrixLines" && int.TryParse(v, out n)) maxMatrixLines = Math.Max(3, Math.Min(40, n));
            else if (k == "MaxLineChars" && int.TryParse(v, out n)) maxLineChars = (n == 0) ? 0 : Math.Max(50, Math.Min(240, n));
            else if (k == "Scale") { float sc; if (float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sc)) hudScale = sc; }
        }

        for (int i = 0; i < PaletteHex.Length; i++) {
            if (string.Equals(PaletteHex[i], textHex, StringComparison.OrdinalIgnoreCase)) {
                cycleIndex = i;
                break;
            }
        }
    }

    void SaveSettings() {
        if (!File.Exists(iconPath)) iconPath = Path.Combine(BaseDir, "hud.ico");
        try {
            File.WriteAllLines(cfgPath, new[] {
                "Corner=" + corner,
                "ShowStats=" + showStats,
                "ShowRadar=" + showRadar,
                "ShowMatrix=" + showMatrix,
                "FilterEnabled=" + filterEnabled,
                "SmartColors=" + smartColors,
                "PinOnTop=" + pinOnTop,
                "BackdropOn=" + backdropOn,
                "BackdropPct=" + backdropPct,
                "BackdropHoverClear=" + backdropHoverClear,
                "CycleColors=" + cycleColors,
                "CycleSeconds=" + cycleSeconds,
                "RadarTitle=" + radarTitle,
                "MatrixTitle=" + matrixTitle,
                "TextHex=" + textHex,
                "FontName=" + fontName,
                "IconPath=" + iconPath,
                "IgnoreKeywords=" + ignoreKeywords,
                "WatchedDrives=" + watchedDrives,
                "MaxRadarLines=" + maxRadarLines,
                "MaxMatrixLines=" + maxMatrixLines,
                "MaxLineChars=" + maxLineChars,
                "Scale=" + hudScale.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
        } catch { }
    }

    void BuildGlyphAtlas() {
        DisposeAfkCache();
        int n = MatrixChars.Length;
        glyphHead = new Bitmap[n];
        glyphMid = new Bitmap[n];
        glyphTail = new Bitmap[n];
        using (var f = new Font("Consolas", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var bHead = new SolidBrush(Color.FromArgb(210, 255, 220)))
        using (var bMid = new SolidBrush(Color.FromArgb(0, 255, 65)))
        using (var bTail = new SolidBrush(Color.FromArgb(0, 100, 28))) {
            for (int i = 0; i < n; i++) {
                string ch = MatrixChars[i].ToString();
                glyphHead[i] = MakeGlyph(ch, f, bHead);
                glyphMid[i] = MakeGlyph(ch, f, bMid);
                glyphTail[i] = MakeGlyph(ch, f, bTail);
            }
        }
    }

    Bitmap MakeGlyph(string ch, Font f, Brush b) {
        Bitmap bmp = new Bitmap(RainCell, RainCell + 2, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(bmp)) {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.DrawString(ch, f, b, 0, 0);
        }
        return bmp;
    }

    void DisposeAfkCache() {
        Bitmap[][] sets = new Bitmap[][] { glyphHead, glyphMid, glyphTail };
        foreach (var set in sets) {
            if (set == null) continue;
            foreach (var b in set) { if (b != null) b.Dispose(); }
        }
        glyphHead = null; glyphMid = null; glyphTail = null;
        if (hudCache != null) { hudCache.Dispose(); hudCache = null; }
    }

    void EnterAfkMode() {
        if (isAfkMode) return;
        isAfkMode = true;
        isPaused = false;
        if (miPause != null) miPause.Checked = false;
        ToggleWatchers(true);

        BuildGlyphAtlas();
        hudCacheTick = Environment.TickCount - 5000;

        var scr = Screen.PrimaryScreen.Bounds;
        int cols = Math.Max(10, scr.Width / RainCell);
        rainDrops = new int[cols];
        rainGlyphs = new int[cols];
        for (int i = 0; i < cols; i++) {
            rainDrops[i] = afkRng.Next(-35, scr.Height / RainCell);
            rainGlyphs[i] = afkRng.Next(MatrixChars.Length);
        }

        if (afkTimer == null) {
            afkTimer = new Timer { Interval = 70 };   // ~14 FPS, plenty for rain
            afkTimer.Tick += (s, e) => {
                if (!isAfkMode) return;
                int maxRows = Screen.PrimaryScreen.Bounds.Height / RainCell;
                for (int i = 0; i < rainDrops.Length; i++) {
                    rainDrops[i]++;
                    if (afkRng.Next(100) < 35) rainGlyphs[i] = afkRng.Next(MatrixChars.Length);
                    if (rainDrops[i] > maxRows + 12 && afkRng.Next(100) > 92) {
                        rainDrops[i] = afkRng.Next(-15, 0);
                    }
                }
                this.Invalidate();
            };
        }

        this.TransparencyKey = Color.Empty;
        this.BackColor = Color.Black;
        this.TopMost = true;
        this.Bounds = scr;

        int exStyle = GetWindowLong(this.Handle, GWL_EXSTYLE);
        SetWindowLong(this.Handle, GWL_EXSTYLE, (exStyle & ~WS_EX_TRANSPARENT & ~WS_EX_NOACTIVATE) | WS_EX_TOOLWINDOW);
        SetWindowPos(this.Handle, new IntPtr(-1), scr.X, scr.Y, scr.Width, scr.Height, 0x0040);

        this.Visible = true;
        this.Activate();
        this.Focus();
        Cursor.Hide();
        afkTimer.Start();
        this.Invalidate();
    }

    void ExitAfkMode() {
        if (!isAfkMode) return;
        isAfkMode = false;
        if (afkTimer != null) afkTimer.Stop();
        Cursor.Show();
        DisposeAfkCache();

        this.TopMost = false;
        this.BackColor = Color.FromArgb(1, 1, 1);
        this.TransparencyKey = Color.FromArgb(1, 1, 1);
        UpdateWindowBoundsAndPosition();
        SendToDesktopLayer();
        this.Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
        if (isAfkMode && keyData == Keys.Escape) {
            ExitAfkMode();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) {
        if (isAfkMode) ExitAfkMode();
        base.OnMouseDoubleClick(e);
    }

    void DrawAfkClock(Graphics g) {
        DateTime now = DateTime.Now;
        string time = now.ToString("HH:mm:ss");
        string date = now.ToString("dddd, d MMMM yyyy");
        float bigPx = Math.Max(48f, this.Height / 12f);
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using (var big = new Font("Consolas", bigPx, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var small = new Font("Consolas", bigPx / 3f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fg = new SolidBrush(Color.FromArgb(0, 255, 65)))
        using (var dim = new SolidBrush(Color.FromArgb(0, 160, 45)))
        using (var back = new SolidBrush(Color.FromArgb(225, 0, 0, 0)))
        using (var pen = new Pen(Color.FromArgb(0, 110, 35))) {
            SizeF ts = g.MeasureString(time, big);
            SizeF ds = g.MeasureString(date, small);
            int w = (int)Math.Max(ts.Width, ds.Width) + 100;
            int h = (int)(ts.Height + ds.Height) + 60;
            int ox = (this.Width - w) / 2;
            int oy = (this.Height - h) / 2;
            g.FillRectangle(back, ox, oy, w, h);
            g.DrawRectangle(pen, ox, oy, w - 1, h - 1);
            g.DrawString(time, big, fg, ox + (w - ts.Width) / 2f, oy + 25);
            g.DrawString(date, small, dim, ox + (w - ds.Width) / 2f, oy + 25 + ts.Height);
        }
    }

    void DrawMatrixRain(Graphics g) {
        g.Clear(Color.Black);
        if (rainDrops == null || glyphHead == null) return;
        int n = MatrixChars.Length;
        for (int c = 0; c < rainDrops.Length; c++) {
            int x = c * RainCell;
            int yHead = rainDrops[c] * RainCell;
            if (yHead >= -RainCell && yHead <= this.Height) g.DrawImageUnscaled(glyphHead[rainGlyphs[c]], x, yHead);
            for (int t = 1; t <= 8; t++) {
                int ty = yHead - (t * RainCell);
                if (ty < -RainCell || ty > this.Height) continue;
                int gi = (c * 7 + t + rainDrops[c] + 1000) % n;
                g.DrawImageUnscaled(t <= 2 ? glyphMid[gi] : glyphTail[gi], x, ty);
            }
        }
    }

    // Width of the widest HUD line, measured the same way the HUD draws it.
    int MeasureHudContentWidth() {
        float maxW = 0f;
        float dpi = 1.0f;
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) {
            dpi = g.DpiY / 96f;
            using (var headerFont = new Font(fontName, 9.0f * hudScale, FontStyle.Bold))
            using (var bodyFont = new Font(fontName, 8.5f * hudScale, FontStyle.Regular)) {
                float charW = g.MeasureString("MMMMMMMMMM", headerFont).Width / 10f;
                lock (lockObj) {
                    if (showStats && telemetrySegments.Count > 0) {
                        int len = 0;
                        foreach (var seg in telemetrySegments) len += seg.Text.Length;
                        maxW = Math.Max(maxW, len * charW);
                    }
                    if (showRadar) {
                        for (int i = 0; i < radarLines.Count; i++) {
                            if (i == 0 && radarHeaderSegments.Count > 0) {
                                int len = 0;
                                foreach (var seg in radarHeaderSegments) len += seg.Text.Length;
                                maxW = Math.Max(maxW, len * charW);
                            } else {
                                maxW = Math.Max(maxW, g.MeasureString(radarLines[i].Text, bodyFont).Width);
                            }
                        }
                    }
                    if (showMatrix && matrixQueue.Count > 0) {
                        maxW = Math.Max(maxW, g.MeasureString(StreamHeader(), headerFont).Width);
                        foreach (var line in matrixQueue) {
                            maxW = Math.Max(maxW, g.MeasureString(line.Text, bodyFont).Width);
                        }
                    }
                }
            }
        }
        return (int)Math.Ceiling(maxW + 14f * hudScale * dpi);
    }

    // Where the backdrop goes: only as wide as the text, hugging the left or right edge like the HUD does.
    Rectangle BackdropRect() {
        Rectangle hb = this.Bounds;
        if (backdropContentW <= 0 || Environment.TickCount - backdropMeasureTick > 500) {
            backdropContentW = MeasureHudContentWidth();
            backdropMeasureTick = Environment.TickCount;
        }
        int w = Math.Max(40, Math.Min(hb.Width, backdropContentW));
        bool right = (corner == "TopRight" || corner == "BottomRight");
        return new Rectangle(right ? hb.Right - w : hb.Left, hb.Top, w, hb.Height);
    }

    void ApplyBackdropSettings() {
        if (miBackdrop != null) miBackdrop.Checked = backdropOn;
        if (backdropTimer != null && !backdropTimer.Enabled) backdropTimer.Start();
    }

    void UpdateBackdrop() {
        bool want = backdropOn && !isAfkMode && !isPaused && this.Visible && this.IsHandleCreated;

        // Nothing to show and fully faded out: hide the window and stop this timer (zero idle cost).
        if (!want && backdropCur <= 0.001) {
            backdropCur = 0;
            if (backdropForm != null && backdropForm.Visible) backdropForm.Hide();
            backdropTimer.Stop();
            return;
        }

        double target = 0;
        if (want) {
            target = backdropPct / 100.0;
            if (backdropHoverClear && BackdropRect().Contains(Cursor.Position)) target = 0;
        }

        if (backdropForm == null) backdropForm = new BackdropForm();
        if (!backdropForm.Visible) {
            backdropForm.Bounds = BackdropRect();
            backdropForm.Show();
        }
        Rectangle br = BackdropRect();
        if (backdropForm.Bounds != br) backdropForm.Bounds = br;

        // Smooth fade in / out
        if (backdropCur < target) backdropCur = Math.Min(target, backdropCur + 0.06);
        else if (backdropCur > target) backdropCur = Math.Max(target, backdropCur - 0.06);
        double op = Math.Round(backdropCur, 2);
        if (Math.Abs(backdropForm.Opacity - op) > 0.001) backdropForm.Opacity = op;

        // Keep the backdrop directly BEHIND the HUD in the window stack (self-healing).
        if (backdropForm.IsHandleCreated && this.IsHandleCreated) {
            if (GetWindow(this.Handle, 2) != backdropForm.Handle) {
                SetWindowPos(backdropForm.Handle, this.Handle, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }
    }

    void SendToDesktopLayer() {
        if (isHidden && !isAfkMode) { this.Visible = false; return; }
        if (!this.IsHandleCreated) return;
        int exStyle = GetWindowLong(this.Handle, GWL_EXSTYLE);
        SetWindowLong(this.Handle, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        this.TopMost = pinOnTop;
        SetWindowPos(this.Handle, pinOnTop ? new IntPtr(-1) : HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void OnLoad(EventArgs e) {
        base.OnLoad(e);
        UpdateWindowBoundsAndPosition();
        SendToDesktopLayer();
    }

    protected override void OnShown(EventArgs e) {
        base.OnShown(e);
        UpdateWindowBoundsAndPosition();
        SendToDesktopLayer();
        this.BeginInvoke(new Action(() => SendToDesktopLayer()));
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x0046 && !isAfkMode && !pinOnTop) {
            SetWindowPos(this.Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        base.WndProc(ref m);
    }

    void ShowBlockSummary() {
    try {
        string folder = Path.Combine(BaseDir, "BlockLogs");
        string dateTag = DateTime.Now.ToString("yyyy-MM-dd");
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "Blocks-" + dateTag + "*.log") : new string[0];
        if (files.Length == 0) {
            MessageBox.Show("No block logs recorded yet for " + dateTag + ".", "Unique Blocks Summary", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var times = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) {
            foreach (var raw in File.ReadAllLines(f)) {
                int idx = raw.IndexOf("] ");
                if (idx < 0) continue;
                string ts = raw.Substring(1, Math.Min(8, idx - 1));
                string entry = raw.Substring(idx + 2);
                int arrow = entry.IndexOf(" -> ");
                if (arrow < 0) continue;
                string app = entry.Substring(0, arrow);
                string dest = entry.Substring(arrow + 4);
                string ipOnly = dest.Contains(":") ? dest.Substring(0, dest.LastIndexOf(':')) : dest;
                if (app == "-" || ipOnly.StartsWith("ff02:", StringComparison.OrdinalIgnoreCase) ||
                    ipOnly.StartsWith("224.0.0.") || ipOnly.StartsWith("192.168.") || ipOnly.StartsWith("10.")) continue;
                string owner = ResolveOwner(ipOnly);
                string key = app + " -> " + (owner != "Unknown (Logged)" ? owner : ipOnly);
                int c;
                counts[key] = counts.TryGetValue(key, out c) ? c + 1 : 1;
                times[key] = ts;
            }
        }
        var outLines = new List<string>();
        outLines.Add("=== UNIQUE BLOCKED TARGETS (" + dateTag + ") ===");
        outLines.Add("Generated: " + DateTime.Now.ToString("HH:mm:ss") + " | Local LAN/Multicast noise hidden");
        outLines.Add(new string('-', 64));
        if (counts.Count == 0) {
            outLines.Add("No external app blocks recorded today.");
        } else {
            foreach (var kv in counts.OrderByDescending(x => x.Value)) {
                outLines.Add(string.Format("[x{0,-5}] Last: {1} | {2}", kv.Value, times[kv.Key], kv.Key));
            }
        }
        string summaryPath = Path.Combine(folder, "Summary-" + dateTag + ".txt");
        File.WriteAllLines(summaryPath, outLines);
        Process.Start(new ProcessStartInfo(summaryPath) { UseShellExecute = true });
    } catch (Exception ex) {
        MessageBox.Show("Could not generate summary: " + ex.Message, "DesktopHUD", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
    // Opens the most recently written file that matches.
    void OpenLatestLog(string sub, string pattern, string what) {
        try {
            string folder = Path.Combine(BaseDir, sub);
            string file = Directory.Exists(folder)
                ? Directory.GetFiles(folder, pattern).OrderByDescending(f => File.GetLastWriteTime(f)).FirstOrDefault()
                : null;
            if (file == null) {
                MessageBox.Show("Nothing logged yet for " + what + ".", "DesktopHUD", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        } catch (Exception ex) {
            MessageBox.Show("Could not open the log: " + ex.Message, "DesktopHUD", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void ResetCounters() {
        try {
            File.WriteAllText(reviewedPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            blockCount = 0; alertCount = 0; newItemCount = 0; seenBlocks.Clear();
            this.Invalidate();
        } catch { }
    }

    // Moves every log into backup\logs-<date>_<time>\ and starts fresh. Nothing is deleted.
    void ArchiveLogs() {
        if (MessageBox.Show("Move all logs to the backup folder and reset the counters?\n\nNothing is deleted.", "Confirm Archive", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        string root = BaseDir;
        int failed = 0;
        try {
            string dest = Path.Combine(root, "backup", "logs-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
            Directory.CreateDirectory(dest);
            string[][] sets = {
                new[] { "", "Matrix-Alerts*.log" }, new[] { "", "Net-Radar-IPs.log" }, new[] { "", "New-Items.log" },
                new[] { "ConnLogs", "Conn-*.log" }, new[] { "BlockLogs", "Blocks-*.log" }, new[] { "BlockLogs", "Summary-*.txt" }
            };
            lock (alertLock) lock (newLock) {
                foreach (var set in sets) {
                    string folder = Path.Combine(root, set[0]);
                    if (!Directory.Exists(folder)) continue;
                    foreach (var file in Directory.GetFiles(folder, set[1])) {
                        try { File.Move(file, Path.Combine(dest, Path.GetFileName(file))); }
                        catch { failed++; }
                    }
                }
                // Forget what was already seen, so it gets logged again
                seenIPs.Clear();
                seenToday.Clear();
                logged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ResetCounters();
            }
            if (failed > 0) MessageBox.Show(failed + " log file(s) could not be moved.", "DesktopHUD", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        } catch (Exception ex) {
            MessageBox.Show("Archive failed: " + ex.Message, "DesktopHUD", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

void SetupTray() {
        Icon ico = File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Shield;
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = true };

        miStats = new ToolStripMenuItem("Show Hardware Telemetry", null, (s, e) => { showStats = !showStats; miStats.Checked = showStats; SaveSettings(); UpdateWindowBoundsAndPosition(); this.Invalidate(); }) { Checked = showStats };
        miRadar = new ToolStripMenuItem("Show " + radarTitle, null, (s, e) => { showRadar = !showRadar; miRadar.Checked = showRadar; SaveSettings(); UpdateWindowBoundsAndPosition(); this.Invalidate(); }) { Checked = showRadar };
        miMatrix = new ToolStripMenuItem("Show " + matrixTitle, null, (s, e) => { showMatrix = !showMatrix; miMatrix.Checked = showMatrix; ToggleWatchers(!isPaused); SaveSettings(); UpdateWindowBoundsAndPosition(); this.Invalidate(); }) { Checked = showMatrix };
        miFilterActive = new ToolStripMenuItem("Enable Noise Filter", null, (s, e) => { filterEnabled = !filterEnabled; miFilterActive.Checked = filterEnabled; SaveSettings(); }) { Checked = filterEnabled };
        miSmartColors = new ToolStripMenuItem("Smart Color Alerts (Orange/Red)", null, (s, e) => { smartColors = !smartColors; miSmartColors.Checked = smartColors; SaveSettings(); this.Invalidate(); }) { Checked = smartColors };
        miCycleColors = new ToolStripMenuItem("Cycle Colors (RGB Mode)", null, (s, e) => {
            cycleColors = !cycleColors;
            miCycleColors.Checked = cycleColors;
            colorCycleTimer.Interval = Math.Max(2, cycleSeconds) * 1000;
            colorCycleTimer.Enabled = cycleColors;
            SaveSettings();
        }) { Checked = cycleColors };

        miPinTop = new ToolStripMenuItem("Pin Always on Top (Click-Through)", null, (s, e) => {
            pinOnTop = !pinOnTop;
            miPinTop.Checked = pinOnTop;
            SendToDesktopLayer();
            SaveSettings();
        }) { Checked = pinOnTop };

        miBackdrop = new ToolStripMenuItem("Dark Backdrop Behind HUD", null, (s, e) => {
            backdropOn = !backdropOn;
            miBackdrop.Checked = backdropOn;
            ApplyBackdropSettings();
            SaveSettings();
        }) { Checked = backdropOn };

        var posMenu = new ToolStripMenuItem("Position");
        posMenu.DropDownItems.Add("Top-Left", null, (s, e) => { corner = "TopLeft"; UpdateWindowBoundsAndPosition(); SaveSettings(); this.Invalidate(); });
        posMenu.DropDownItems.Add("Top-Right", null, (s, e) => { corner = "TopRight"; UpdateWindowBoundsAndPosition(); SaveSettings(); this.Invalidate(); });
        posMenu.DropDownItems.Add("Bottom-Left", null, (s, e) => { corner = "BottomLeft"; UpdateWindowBoundsAndPosition(); SaveSettings(); this.Invalidate(); });
        posMenu.DropDownItems.Add("Bottom-Right", null, (s, e) => { corner = "BottomRight"; UpdateWindowBoundsAndPosition(); SaveSettings(); this.Invalidate(); });

        var miSettings = new ToolStripMenuItem("Settings & Customization...", null, (s, e) => OpenSettingsDialog());

        var miLogs = new ToolStripMenuItem("Logs && Alerts");
        ((ToolStripDropDownMenu)miLogs.DropDown).Renderer = menu.Renderer;
        miLogs.DropDownItems.Add("Open Block Summary Log", null, (s, e) => ShowBlockSummary());
        miLogs.DropDownItems.Add("Open Alert Log", null, (s, e) => OpenLatestLog("", "Matrix-Alerts*.log", "alerts"));
        miLogs.DropDownItems.Add("Open Unknown IP Log", null, (s, e) => OpenLatestLog("", "Net-Radar-IPs.log", "unknown IPs"));
        miLogs.DropDownItems.Add("Open IP History Log", null, (s, e) => OpenLatestLog("ConnLogs", "Conn-*.log", "connections"));
        miLogs.DropDownItems.Add("Open New Items Log", null, (s, e) => OpenLatestLog("", "New-Items.log", "new items"));
        miLogs.DropDownItems.Add(new ToolStripSeparator());
        miLogs.DropDownItems.Add("Reset Counters", null, (s, e) => {
            if (MessageBox.Show("Reset Blk, Alrt and NEW to 0?\n\nLog files are not deleted.", "Confirm Reset", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ResetCounters();
        });
        miLogs.DropDownItems.Add("Archive Logs && Reset", null, (s, e) => ArchiveLogs());

        var miPanicClean = new ToolStripMenuItem("Panic Clean (Wipe Caches)", null, (s, e) => {
            if (MessageBox.Show("Run Panic Clean now?\n\nThis will close Brave & Explorer and wipe privacy caches.", "Confirm Panic Clean", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            string panicExe = Path.Combine(BaseDir, "Panic-Clean.exe");
            if (File.Exists(panicExe)) {
                try {
                    Process.Start(new ProcessStartInfo(panicExe) {
                        WorkingDirectory = BaseDir,
                        UseShellExecute = true
                    });
                } catch { }
            }
        });




        var miHide = new ToolStripMenuItem("Hide (Keep Logging)");
        miHide.Click += (s, e) => {
            isHidden = !isHidden;
            miHide.Checked = isHidden;
            if (isHidden && isPaused) {
                isPaused = false;
                miPause.Checked = false;
                ToggleWatchers(true);
            }
            this.Visible = !isHidden && !isPaused;
            if (this.Visible) SendToDesktopLayer();
        };

        miPause = new ToolStripMenuItem("Pause / Hide All", null, (s, e) => {
            isPaused = !isPaused;
            miPause.Checked = isPaused;
            ToggleWatchers(!isPaused);
            this.Visible = !isPaused && !isHidden;
            if (this.Visible) SendToDesktopLayer();
        });

        var miExit = new ToolStripMenuItem("Exit DesktopHUD", null, (s, e) => {
            if (MessageBox.Show("Exit DesktopHUD?\n\nNothing will be logged until you start it again.", "Confirm Exit", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ToggleWatchers(false);
            trayIcon.Visible = false;
            Application.Exit();
        });

                menu.Items.AddRange(new ToolStripItem[] { miStats, miRadar, miMatrix, miFilterActive, miSmartColors, miCycleColors, miPinTop, miBackdrop, posMenu, new ToolStripSeparator(), miSettings, miLogs, miPanicClean, new ToolStripSeparator(), miHide, miPause, miExit });

        miPanicClean.Available = File.Exists(Path.Combine(BaseDir, "Panic-Clean.exe"));

        trayIcon = new NotifyIcon { Icon = ico, Text = "DesktopHUD v2", ContextMenuStrip = menu, Visible = true };
        trayIcon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) menu.Show(Cursor.Position); };
    }

    void OpenSettingsDialog() {
        float dpi = 1.0f;
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) { dpi = g.DpiX / 96f; }
        Func<int, int> S = v => (int)Math.Round(v * dpi);

        int dlgH = Math.Min(S(790), Screen.PrimaryScreen.WorkingArea.Height - S(90));
        Form dlg = new Form {
            Text = "DesktopHUD v2 Settings",
            ClientSize = new Size(S(505), dlgH),
            FormBorderStyle = FormBorderStyle.Sizable,
            MinimumSize = new Size(S(505), S(360)),
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen,
            BackColor = Color.FromArgb(24, 24, 24),
            ForeColor = Color.FromArgb(230, 230, 230),
            Font = new Font("Segoe UI", 9.5f)
        };

        int yPos = S(16);
        int step = S(35);
        int colX = S(205);

        Label lbl1 = new Label { Text = "Radar Section Title:", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        TextBox txtRadar = new TextBox { Text = radarTitle, Location = new Point(colX, yPos), Width = S(260), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        yPos += step;

        Label lbl2 = new Label { Text = "Matrix Section Title:", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        TextBox txtMatrix = new TextBox { Text = matrixTitle, Location = new Point(colX, yPos), Width = S(260), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        yPos += step;

        Label lbl3 = new Label { Text = "Default Text Color:", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        ComboBox cmbColor = new ComboBox { Location = new Point(colX, yPos), Width = S(155), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White };
        cmbColor.Items.AddRange(new object[] { "Matrix Green (#00FF41)", "Cyber Cyan (#00E5FF)", "Amber Gold (#FFB300)", "Ghost White (#F0F0F0)", "Crimson Red (#FF3B30)", "Neon Purple (#D500F9)" });
        for (int i = 0; i < cmbColor.Items.Count; i++) {
            if (cmbColor.Items[i].ToString().IndexOf(textHex, StringComparison.OrdinalIgnoreCase) >= 0) {
                cmbColor.SelectedIndex = i;
                break;
            }
        }
        if (cmbColor.SelectedIndex < 0) cmbColor.SelectedIndex = 0;

        TextBox txtHex = new TextBox { Text = textHex, Location = new Point(colX + S(162), yPos), Width = S(98), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        cmbColor.SelectedIndexChanged += (s, e) => {
            if (cmbColor.SelectedItem == null) return;
            var m = Regex.Match(cmbColor.SelectedItem.ToString(), @"#[0-9A-Fa-f]{6}");
            if (m.Success) txtHex.Text = m.Value;
        };
        yPos += step;

        CheckBox chkCycleColors = new CheckBox {
            Text = "RGB Color Cycle (every sec):",
            Checked = cycleColors,
            Location = new Point(S(16), yPos + S(2)),
            AutoSize = true
        };
        NumericUpDown numCycleSec = new NumericUpDown {
            Minimum = 2,
            Maximum = 3600,
            Value = Math.Max(2, Math.Min(3600, cycleSeconds)),
            Location = new Point(colX, yPos),
            Width = S(75),
            BackColor = Color.FromArgb(38, 38, 38),
            ForeColor = Color.White
        };
        yPos += step;

        CheckBox chkSmartColors = new CheckBox {
            Text = "Enable Smart Color Alerts (Orange warnings / Red threats & max loads)",
            Checked = smartColors,
            Location = new Point(S(16), yPos + S(2)),
            AutoSize = true
        };
        yPos += step;

        Label lblFont = new Label { Text = "HUD Font Style:", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        ComboBox cmbFont = new ComboBox { Location = new Point(colX, yPos), Width = S(260), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White };
        // List every font, but tag the ones this PC doesn't have (Windows would silently swap in a different font).
        string notInst = " (not installed)";
        string[] fontCandidates = { "Lucida Console", "Consolas", "Cascadia Mono", "Courier New", "OCR A Extended", "MS Gothic", "Matrix Code NFI" };
        var installedFonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fam in FontFamily.Families) installedFonts.Add(fam.Name);
        foreach (var fc in fontCandidates) {
            cmbFont.Items.Add(installedFonts.Contains(fc) ? fc : fc + notInst);
        }
        if (cmbFont.Items.Contains(fontName)) cmbFont.SelectedItem = fontName;
        else if (cmbFont.Items.Contains(fontName + notInst)) cmbFont.SelectedItem = fontName + notInst;
        else cmbFont.SelectedIndex = 0;
        yPos += step;

        Label lblLines = new Label { Text = "Max Lines (Radar / Matrix):", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        NumericUpDown numRadar = new NumericUpDown { Minimum = 3, Maximum = 35, Value = maxRadarLines, Location = new Point(colX, yPos), Width = S(75), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White };
        NumericUpDown numMatrix = new NumericUpDown { Minimum = 3, Maximum = 40, Value = maxMatrixLines, Location = new Point(colX + S(85), yPos), Width = S(75), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White };
        yPos += step;

        Label lblMaxChars = new Label { Text = "Max Line Length:", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        NumericUpDown numMaxChars = new NumericUpDown {
            Minimum = 0,
            Maximum = 240,
            Value = Math.Max(0, Math.Min(240, maxLineChars)),
            Location = new Point(colX, yPos),
            Width = S(75),
            BackColor = Color.FromArgb(38, 38, 38),
            ForeColor = Color.White
        };
        Label lblCharsHint = new Label { Text = "chars (default: 86)", Location = new Point(colX + S(85), yPos + S(3)), AutoSize = true, ForeColor = Color.FromArgb(160, 160, 160) };
        yPos += step;

        Label lblDrives = new Label { Text = "Watched Drives:", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        TextBox txtDrives = new TextBox { Text = watchedDrives, Location = new Point(colX, yPos), Width = S(175), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Button btnAddDrive = new Button { Text = "+ Drive", Location = new Point(colX + S(182), yPos - S(1)), Width = S(78), Height = S(26), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(45, 45, 45) };
        btnAddDrive.Click += (s, e) => {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog { Description = "Select a drive or folder root to monitor" }) {
                if (fbd.ShowDialog() == DialogResult.OK) {
                    string root = Path.GetPathRoot(fbd.SelectedPath);
                    if (!string.IsNullOrEmpty(root) && txtDrives.Text.IndexOf(root, StringComparison.OrdinalIgnoreCase) < 0) {
                        txtDrives.Text = string.IsNullOrWhiteSpace(txtDrives.Text) ? root : txtDrives.Text.Trim().TrimEnd(',') + ", " + root;
                    }
                }
            }
        };
        yPos += step;

        Label lbl4 = new Label { Text = "Tray Icon (.ico):", Location = new Point(S(16), yPos + S(3)), AutoSize = true };
        TextBox txtIcon = new TextBox { Text = iconPath, Location = new Point(colX, yPos), Width = S(175), BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        Button btnBrowse = new Button { Text = "Browse...", Location = new Point(colX + S(182), yPos - S(1)), Width = S(78), Height = S(26), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(45, 45, 45) };
        btnBrowse.Click += (s, e) => {
            using (OpenFileDialog ofd = new OpenFileDialog { InitialDirectory = BaseDir, Filter = "Icon Files (*.ico)|*.ico" }) {
                if (ofd.ShowDialog() == DialogResult.OK) txtIcon.Text = ofd.FileName;
            }
        };
        yPos += S(38);

        Label lbl5 = new Label { Text = "Hide Words / Apps in Matrix (comma-separated):", Location = new Point(S(16), yPos), AutoSize = true };
        yPos += S(24);
        TextBox txtIgnore = new TextBox { Text = ignoreKeywords, Location = new Point(S(16), yPos), Width = S(449), Height = S(80), Multiline = true, BackColor = Color.FromArgb(38, 38, 38), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
        yPos += S(92);

        Label lblScale = new Label { Text = "HUD Size (" + (int)(hudScale * 100) + "%):", Location = new Point(S(16), yPos + S(6)), AutoSize = true };
        TrackBar trkScale = new TrackBar { Minimum = 70, Maximum = 160, TickFrequency = 10, Value = Math.Max(70, Math.Min(160, (int)(hudScale * 100))), Location = new Point(colX - S(5), yPos), Width = S(270), BackColor = Color.FromArgb(24, 24, 24) };
        trkScale.Scroll += (s, e) => { lblScale.Text = "HUD Size (" + trkScale.Value + "%):"; };
        lblScale.MouseDoubleClick += (s, e) => { dlg.Close(); this.BeginInvoke(new Action(EnterAfkMode)); };
        yPos += S(54);

        CheckBox chkBackdrop = new CheckBox { Text = "Dark backdrop behind the HUD (readable over bright windows)", Checked = backdropOn, Location = new Point(S(16), yPos + S(2)), AutoSize = true };
        yPos += step;

        Label lblBdOp = new Label { Text = "Backdrop Opacity (" + backdropPct + "%):", Location = new Point(S(16), yPos + S(6)), AutoSize = true };
        TrackBar trkBackdrop = new TrackBar { Minimum = 5, Maximum = 90, TickFrequency = 5, Value = Math.Max(5, Math.Min(90, backdropPct)), Location = new Point(colX - S(5), yPos), Width = S(270), BackColor = Color.FromArgb(24, 24, 24) };
        trkBackdrop.Scroll += (s, e) => { lblBdOp.Text = "Backdrop Opacity (" + trkBackdrop.Value + "%):"; };
        yPos += S(48);

        CheckBox chkBdHover = new CheckBox { Text = "Fade the backdrop away while the mouse is over the HUD", Checked = backdropHoverClear, Location = new Point(S(16), yPos + S(2)), AutoSize = true };
        yPos += step;

        Button btnSave = new Button { Text = "Save & Apply", Location = new Point(S(275), S(10)), Width = S(100), Height = S(32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0, 130, 45), ForeColor = Color.White };
        Button btnClose = new Button { Text = "Close", Location = new Point(S(385), S(10)), Width = S(100), Height = S(32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(50, 50, 50), ForeColor = Color.White };

        btnSave.Click += (s, e) => {
            radarTitle = string.IsNullOrWhiteSpace(txtRadar.Text) ? "NET-RADAR" : txtRadar.Text.Trim();
            matrixTitle = string.IsNullOrWhiteSpace(txtMatrix.Text) ? "MINI-MATRIX STREAM" : txtMatrix.Text.Trim();
            textHex = Regex.IsMatch(txtHex.Text.Trim(), @"^#[0-9A-Fa-f]{6}$") ? txtHex.Text.Trim() : "#00FF41";

            cycleColors = chkCycleColors.Checked;
            cycleSeconds = (int)numCycleSec.Value;
            miCycleColors.Checked = cycleColors;
            colorCycleTimer.Interval = Math.Max(2, cycleSeconds) * 1000;
            colorCycleTimer.Enabled = cycleColors;

            for (int i = 0; i < PaletteHex.Length; i++) {
                if (string.Equals(PaletteHex[i], textHex, StringComparison.OrdinalIgnoreCase)) {
                    cycleIndex = i;
                    break;
                }
            }

            smartColors = chkSmartColors.Checked;
            miSmartColors.Checked = smartColors;
            fontName = cmbFont.SelectedItem != null ? cmbFont.SelectedItem.ToString().Replace(notInst, "") : "Lucida Console";
            maxRadarLines = (int)numRadar.Value;
            maxMatrixLines = (int)numMatrix.Value;
            int rawChars = (int)numMaxChars.Value;
            maxLineChars = (rawChars > 0 && rawChars < 50) ? 50 : rawChars;
            watchedDrives = txtDrives.Text.Trim();
            ignoreKeywords = txtIgnore.Text.Trim();

            if (File.Exists(txtIcon.Text.Trim()) && txtIcon.Text.Trim() != iconPath) {
                iconPath = txtIcon.Text.Trim();
                try { trayIcon.Icon = new Icon(iconPath); } catch { }
            }
            miRadar.Text = "Show " + radarTitle;
            miMatrix.Text = "Show " + matrixTitle;
            hudScale = trkScale.Value / 100f;
            backdropOn = chkBackdrop.Checked;
            backdropPct = trkBackdrop.Value;
            backdropHoverClear = chkBdHover.Checked;
            ApplyBackdropSettings();

            lock (lockObj) {
                while (matrixQueue.Count > maxMatrixLines) matrixQueue.Dequeue();
            }

            SyncDriveWatchers();
            SaveSettings();
            UpdateData();
            UpdateWindowBoundsAndPosition();
            SendToDesktopLayer();
            this.Invalidate();
        };
        btnClose.Click += (s, e) => dlg.Close();

        Panel body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(24, 24, 24) };
        body.AutoScrollMargin = new Size(0, S(16));
        Panel foot = new Panel { Dock = DockStyle.Bottom, Height = S(54), BackColor = Color.FromArgb(24, 24, 24) };
        foot.Controls.Add(btnSave);
        foot.Controls.Add(btnClose);
        body.Controls.AddRange(new Control[] {
            lbl1, txtRadar, lbl2, txtMatrix, lbl3, cmbColor, txtHex,
            chkCycleColors, numCycleSec, chkSmartColors,
            lblFont, cmbFont, lblLines, numRadar, numMatrix,
            lblMaxChars, numMaxChars, lblCharsHint,
            lblDrives, txtDrives, btnAddDrive, lbl4, txtIcon, btnBrowse,
            lbl5, txtIgnore, lblScale, trkScale, chkBackdrop, lblBdOp, trkBackdrop, chkBdHover
        });
        dlg.Controls.Add(body);
        dlg.Controls.Add(foot);
        dlg.ShowDialog();
    }

    List<string> ParseConfiguredDrives() {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(watchedDrives)) return list;
        foreach (var raw in watchedDrives.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)) {
            string d = raw.Trim();
            if (d.Length == 1 && char.IsLetter(d[0])) d = d.ToUpper() + @":\";
            else if (d.Length == 2 && d[1] == ':') d = d.ToUpper() + @"\";
            if (!string.IsNullOrWhiteSpace(d) && !list.Contains(d, StringComparer.OrdinalIgnoreCase)) list.Add(d);
        }
        return list;
    }

    bool IsWindowsStuff(string name) {
        string[] exact = { "Packages", "ConnectedDevicesPlatform", "D3DSCache", "CrashDumps", "Comms",
            "PeerDistRepub", "PlaceholderTileLogoFolder", "Publishers", "VirtualStore", "SoftwareDistribution",
            "USOPrivate", "USOShared", "regid.1991-06.com.microsoft", "desktop.ini", "IconCache.db" };
        string[] starts = { "Microsoft", "Windows", "ntuser", "~" };
        if (exact.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        if (starts.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return true;
    return false;
    }

    // Fed by the drive watchers the stream already uses, so there is no scanning.
    void NoteNew(string path) {
        try {
            if (!Directory.Exists(path)) return; // folders only
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\";
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) + "\\";
            string root = path.StartsWith(user, StringComparison.OrdinalIgnoreCase) ? user
                : path.StartsWith(progData, StringComparison.OrdinalIgnoreCase) ? progData : null;
            if (root == null) return;
        string[] parts = path.Substring(root.Length).Split('\\');
        for (int i = 0; i < parts.Length; i++) {
            if (parts[i].Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && i > 0 && parts.Length > i + 1) continue;
            if (IsWindowsStuff(parts[i])) return;
        }

            lock (newLock) {
                LoadNewLog();
                // A new folder covers everything that lands inside it.
                for (string p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                    if (logged.Contains(p)) return;
                logged.Add(path);
                File.AppendAllLines(newLogPath, new[] { "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + path });
                newItemCount++;
            }
        } catch { }
    }

    void LoadNewLog() {
        if (logged != null) return;
        logged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(newLogPath))
            foreach (var l in File.ReadAllLines(newLogPath)) logged.Add(l.Substring(l.IndexOf("] ") + 2));
        newItemCount = CountSince("New-Items*.log");
    }

    // Every 10 seconds: drop logged folders that no longer exist.
    void NewItemTick() {
        try {
            lock (newLock) {
                LoadNewLog();
            }
        } catch { }
    }

    string StreamHeader() {
        return "=== " + matrixTitle + " | NEW: " + newItemCount + " ===";
    }

    void SyncDriveWatchers() {
        var desired = ParseConfiguredDrives();
        var readyDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!isPaused) {
            foreach (var d in desired) {
                try {
                    string root = Path.GetPathRoot(d);
                    if (!string.IsNullOrEmpty(root)) {
                        DriveInfo di = new DriveInfo(root);
                        if (di.IsReady && Directory.Exists(d)) readyDrives.Add(d);
                    }
                } catch { }
            }
        }

        var toRemove = activeDriveWatchers.Keys.Where(k => !readyDrives.Contains(k)).ToList();
        foreach (var k in toRemove) {
            try {
                activeDriveWatchers[k].EnableRaisingEvents = false;
                activeDriveWatchers[k].Dispose();
            } catch { }
            activeDriveWatchers.Remove(k);
        }

        foreach (var d in readyDrives) {
            if (activeDriveWatchers.ContainsKey(d)) continue;
            try {
                var w = new FileSystemWatcher(d, "*.*") { IncludeSubdirectories = true, InternalBufferSize = 65536 };
                w.Created += (s, e) => { NoteNew(e.FullPath); PushMatrix("[FILE+] " + e.FullPath, AlertLevel.Normal); };
                w.Changed += (s, e) => PushMatrix("[FILE~] " + e.FullPath, AlertLevel.Normal);
                w.Deleted += (s, e) => PushMatrix("[FILE-] " + e.FullPath, AlertLevel.Warning);
                w.Renamed += (s, e) => { if (Directory.Exists(e.FullPath)) NoteNew(e.FullPath); PushMatrix("[FILE>] " + e.FullPath, AlertLevel.Normal); };
                w.Error += (s, e) => {
                    try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
                    activeDriveWatchers.Remove(d);
                };
                w.EnableRaisingEvents = true;
                activeDriveWatchers[d] = w;
            } catch { }
        }
    }

    void StartProcessWatchers() {
        try {
            procStartWatcher = new ManagementEventWatcher("SELECT * FROM __InstanceCreationEvent WITHIN 0.2 WHERE TargetInstance ISA 'Win32_Process'");
            procStartWatcher.EventArrived += (s, e) => {
                var obj = (ManagementBaseObject)e.NewEvent["TargetInstance"];
                string name = obj["Name"] != null ? obj["Name"].ToString() : "";
                string path = obj["ExecutablePath"] != null ? obj["ExecutablePath"].ToString() : "";
                bool suspiciousPath = Regex.IsMatch(path, @"\\(Temp|Downloads|AppData)\\", RegexOptions.IgnoreCase);
                string line = (suspiciousPath ? "[ALERT] " : "[PROC+] ") + name;
                PushMatrix(line, suspiciousPath ? AlertLevel.Critical : AlertLevel.Normal);
                if (suspiciousPath) SaveAlert("[PROC+] " + name + " (" + path + ")");
            };
            procStartWatcher.Start();

            procStopWatcher = new ManagementEventWatcher("SELECT * FROM __InstanceDeletionEvent WITHIN 0.2 WHERE TargetInstance ISA 'Win32_Process'");
            procStopWatcher.EventArrived += (s, e) => {
                var obj = (ManagementBaseObject)e.NewEvent["TargetInstance"];
                string name = obj["Name"] != null ? obj["Name"].ToString() : "";
                PushMatrix("[PROC-] " + name, AlertLevel.Warning);
            };
            procStopWatcher.Start();
        } catch { }
    }

    void ToggleWatchers(bool enable) {
        if (enable) SyncDriveWatchers();
        else {
            foreach (var w in activeDriveWatchers.Values) {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            activeDriveWatchers.Clear();
        }

        try {
            if (enable) {
                if (procStartWatcher != null) procStartWatcher.Start();
                if (procStopWatcher != null) procStopWatcher.Start();
            } else {
                if (procStartWatcher != null) procStartWatcher.Stop();
                if (procStopWatcher != null) procStopWatcher.Stop();
            }
        } catch { }
    }

    bool IsFilteredOut(string msg) {
        if (!filterEnabled || string.IsNullOrWhiteSpace(ignoreKeywords)) return false;
        var terms = ignoreKeywords.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in terms) {
            string term = raw.Trim();
            if (term.Length > 0 && msg.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }
        return false;
    }

    void PushMatrix(string msg, AlertLevel level) {
        if (!showMatrix || isPaused) return;
    if (msg.IndexOf(BaseDir + "\\", StringComparison.OrdinalIgnoreCase) >= 0 || msg.IndexOf(@"\winevt\Logs\Security.evtx", StringComparison.OrdinalIgnoreCase) >= 0) return;
    if (IsFilteredOut(msg)) return;
        string stamped = DateTime.Now.ToString("HH:mm:ss") + " " + msg;
        if (maxLineChars > 0 && stamped.Length > maxLineChars) {
            stamped = stamped.Substring(0, Math.Max(4, maxLineChars - 3)) + "...";
        }
        lock (lockObj) {
            matrixQueue.Enqueue(new ColoredLine(stamped, level));
            while (matrixQueue.Count > maxMatrixLines) matrixQueue.Dequeue();
        }
    }

    readonly object alertLock = new object();

    void SaveAlert(string line) {
        lock (alertLock) try {
            string entry = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + line;
            File.AppendAllLines(alertLogPath, new[] { entry });
            alertCount++;
            if (File.ReadAllLines(alertLogPath).Length >= 500) {
                File.Move(alertLogPath, alertLogPath.Replace(".log", "-" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + ".log"));
            }
        } catch { }
    }

    string FormatRate(double bytesPerSec) {
        if (bytesPerSec < 0) bytesPerSec = 0;
        if (bytesPerSec >= 1024.0 * 1024.0) {
            return string.Format("{0:0.0}MB/s", bytesPerSec / (1024.0 * 1024.0));
        }
        return string.Format("{0:0}KB/s", bytesPerSec / 1024.0);
    }

    void GetNetThroughput(out string downStr, out double downMBs, out string upStr, out double upMBs) {
        downStr = "\u25BC 0KB/s";
        upStr = "\u25B2 0KB/s";
        downMBs = 0;
        upMBs = 0;
        try {
            long totalRecv = 0, totalSent = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                var stats = nic.GetIPv4Statistics();
                totalRecv += stats.BytesReceived;
                totalSent += stats.BytesSent;
            }

            DateTime now = DateTime.UtcNow;
            double downRate = 0, upRate = 0;
            if (prevBytesRecv >= 0 && prevNetSampleTime != DateTime.MinValue) {
                double sec = (now - prevNetSampleTime).TotalSeconds;
                if (sec > 0.1 && totalRecv >= prevBytesRecv && totalSent >= prevBytesSent) {
                    downRate = (totalRecv - prevBytesRecv) / sec;
                    upRate = (totalSent - prevBytesSent) / sec;
                }
            }

            prevBytesRecv = totalRecv;
            prevBytesSent = totalSent;
            prevNetSampleTime = now;

            downMBs = downRate / (1024.0 * 1024.0);
            upMBs = upRate / (1024.0 * 1024.0);
            downStr = "\u25BC " + FormatRate(downRate);
            upStr = "\u25B2 " + FormatRate(upRate);
        } catch { }
    }

    static bool IsThreat(string owner) {
        return owner.StartsWith("Malware");
    }

    string ResolveOwner(string ip) {
        if (Regex.IsMatch(ip, @"^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[0-1])\.)")) return "Local LAN / Router";
        if (Regex.IsMatch(ip, @"^(104\.(1[6-9]|2[0-9]|3[0-1])\.|172\.6[4-7]\.|1\.1\.1\.1|1\.0\.0\.1)")) return "Cloudflare CDN";
        if (Regex.IsMatch(ip, @"^(140\.248\.|151\.101\.|199\.232\.)")) return "Fastly CDN";
        if (Regex.IsMatch(ip, @"^(155\.133\.|162\.254\.|208\.64\.20[0-3]\.)")) return "Valve / Steam";
        if (Regex.IsMatch(ip, @"^(142\.25[0-1]\.|172\.217\.|216\.58\.|8\.8\.[84]\.[84])")) return "Google Infra";
        if (Regex.IsMatch(ip, @"^(20\.|40\.|52\.|13\.(6[4-9]|[7-9][0-9]|10[0-7])\.)")) return "Microsoft / Azure";
        if (Regex.IsMatch(ip, @"^(3\.|54\.|18\.|35\.)")) return "Amazon AWS";
        if (Regex.IsMatch(ip, @"^(185\.159\.15[6-9]\.|149\.154\.|193\.148\.18\.)")) return "Proton / Privacy";
        if (Regex.IsMatch(ip, @"^(185\.213\.15[4-5]\.|193\.138\.218\.)")) return "Mullvad VPN";
        if (Regex.IsMatch(ip, @"^(23\.|184\.(2[4-9]|3[0-9]|5[0-1]|8[4-7])\.|72\.145\.)")) return "Akamai CDN";
        if (Regex.IsMatch(ip, @"^(204\.79\.|134\.33\.)")) return "Microsoft / Azure";
        if (Regex.IsMatch(ip, @"^(192\.178\.)")) return "Google Infra";
        if (Regex.IsMatch(ip, @"^(93\.123\.)")) return "G-Core Labs CDN";
        if (Regex.IsMatch(ip, @"^(2600:9000:|2600:1f13:)")) return "Amazon AWS (IPv6)";
        if (Regex.IsMatch(ip, @"^(188\.114\.|2606:4700:)")) return "Cloudflare CDN";
        if (Regex.IsMatch(ip, @"^(2a04:4e42:)")) return "Fastly CDN (IPv6)";
        if (Regex.IsMatch(ip, @"^(185\.25\.182\.)")) return "Valve / Steam";
        if (Regex.IsMatch(ip, @"^(34\.|2a00:1450:|2001:4860:)")) return "Google / YouTube";
        if (Regex.IsMatch(ip, @"^(100\.2[0-3]\.)")) return "Amazon AWS";
        if (Regex.IsMatch(ip, @"^(95\.101\.|2\.1[6-9]\.|2a01:bc80:)")) return "Akamai CDN";
        if (Regex.IsMatch(ip, @"^(160\.79\.104\.)")) return "Anthropic (Claude)";
        if (Regex.IsMatch(ip, @"^(2620:127:f00f:)")) return "Shopify CDN";
        if (Regex.IsMatch(ip, @"^(32\.189\.)")) return "AT&T Cloud";
        if (Regex.IsMatch(ip, @"^(92\.122\.)")) return "Akamai CDN";


        if (Regex.IsMatch(ip, @"^(140\.82\.|185\.199\.10[8-9]\.|185\.199\.11[0-1]\.|2606:50c0:)")) return "GitHub / Pages";
    if (Regex.IsMatch(ip, @"^(44\.236\.|50\.112\.|176\.34\.|63\.176\.|2600:1f14:|2a05:d014:)")) return "Amazon AWS";
    if (Regex.IsMatch(ip, @"^(162\.159\.|2a06:98c1:)")) return "Cloudflare CDN";
    if (Regex.IsMatch(ip, @"^(2\.21\.|92\.123\.|2a02:26f0:)")) return "Akamai CDN";
    if (Regex.IsMatch(ip, @"^(57\.14[4-5]\.)")) return "Meta / Facebook";
    if (Regex.IsMatch(ip, @"^(74\.125\.)")) return "Google Infra";
    if (Regex.IsMatch(ip, @"^(150\.171\.)")) return "Microsoft / Azure";
    if (Regex.IsMatch(ip, @"^(192\.0\.77\.)")) return "Automattic / WP";
    if (Regex.IsMatch(ip, @"^(185\.15\.59\.)")) return "Wikimedia";
    if (Regex.IsMatch(ip, @"^(77\.88\.|87\.250\.|37\.9\.|5\.45\.|5\.255\.|213\.180\.)")) return "Yandex Infra";
    if (Regex.IsMatch(ip, @"^(104\.194\.|104\.243\.|209\.222\.)")) return "CDN / Hosting (104/209)";
    if (Regex.IsMatch(ip, @"^(32\.185\.)")) return "AT&T Cloud";

        if (Regex.IsMatch(ip, @"^(195\.26\.87\.)")) return "Malware C2 (Bopl)";
    if (Regex.IsMatch(ip, @"^(2600:190[0-9a-f]:|2620:0:890:|199\.36\.158\.)", RegexOptions.IgnoreCase)) return "Google Cloud / Firebase";
    if (Regex.IsMatch(ip, @"^(195\.181\.172\.|2a02:6ea0:)", RegexOptions.IgnoreCase)) return "CDN77 / Datacamp";
    if (Regex.IsMatch(ip, @"^(190\.2\.|2a00:7c80:)", RegexOptions.IgnoreCase)) return "WorldStream NL";
    if (Regex.IsMatch(ip, @"^(50\.7\.)")) return "FDCServers CDN";
    return "Unknown (Logged)";
    }

    // ---- Health alerts: one popup per incident ----
    class Incident {
        DateTime badSince, goodSince;
        bool fired;
        // True once, when the problem has lasted long enough. Re-arms after 60s of normal.
        public bool Check(bool bad, int seconds, DateTime now) {
            if (bad) {
                goodSince = DateTime.MinValue;
                if (badSince == DateTime.MinValue) badSince = now;
                if (!fired && (now - badSince).TotalSeconds >= seconds) { fired = true; return true; }
            } else if (!fired) {
                badSince = DateTime.MinValue;
            } else {
                if (goodSince == DateTime.MinValue) goodSince = now;
                if ((now - goodSince).TotalSeconds >= 60) { fired = false; badSince = DateTime.MinValue; }
            }
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    Incident hotGpu = new Incident(), idleLoad = new Incident(), fullRam = new Incident();
    DateTime lastHealthCheck = DateTime.MinValue;

    void CheckHealth() {
        DateTime now = DateTime.Now;
        // After sleep or pause, start the timers over.
        if ((now - lastHealthCheck).TotalSeconds > 30) { hotGpu = new Incident(); idleLoad = new Incident(); fullRam = new Incident(); }
        lastHealthCheck = now;

        var input = new LASTINPUTINFO { cbSize = 8 };
        double idleSec = GetLastInputInfo(ref input) ? unchecked((uint)Environment.TickCount - input.dwTime) / 1000.0 : 0;
        int cpu = HardwareMonitor.LastCpu, gpu = HardwareMonitor.LastGpu, temp = HardwareMonitor.LastTemp, ram = HardwareMonitor.LastRam;

        if (hotGpu.Check(temp >= 85, 30, now))
            Warn("GPU is at " + temp + "C. Check fans, dust and airflow.");
        if (idleLoad.Check(idleSec >= 600 && (cpu >= 80 || gpu >= 80), 300, now))
            Warn("Heavy load while you are away (CPU " + cpu + "%, GPU " + gpu + "%). Check Task Manager.");
        if (fullRam.Check(ram >= 92, 180, now))
            Warn("RAM has stayed at " + ram + "%. Something may be leaking memory.");
    }

    void Warn(string text) {
        SaveAlert("[HEALTH] " + text);
        if (trayIcon != null) trayIcon.ShowBalloonTip(10000, "DesktopHUD warning", text, ToolTipIcon.Warning);
    }

    void ArchiveBlockEvent(string line) {
    try {
        string folder = Path.Combine(BaseDir, "BlockLogs");
        Directory.CreateDirectory(folder);
        string dateTag = DateTime.Now.ToString("yyyy-MM-dd");
        string path = Path.Combine(folder, "Blocks-" + dateTag + ".log");
        int part = 2;
        while (File.Exists(path) && new FileInfo(path).Length > 52428800L) {
            path = Path.Combine(folder, "Blocks-" + dateTag + "_" + part + ".log");
            part++;
        }
        File.AppendAllLines(path, new[] { "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line });
    } catch { }
}

void UpdateData() {
        var latestSegments = HardwareMonitor.GetTelemetrySegments(ParseConfiguredDrives());
        CheckHealth();

        var newRadar = new List<ColoredLine>();
        var newRadarHeader = new List<TelemetrySegment>();
        try {
            string downStr, upStr;
            double downMBs, upMBs;
            GetNetThroughput(out downStr, out downMBs, out upStr, out upMBs);

            var ipProps = IPGlobalProperties.GetIPGlobalProperties();
            var conns = ipProps.GetActiveTcpConnections()
                .Where(c => c.State == TcpState.Established || c.State == TcpState.SynSent)
                .Where(c => !c.RemoteEndPoint.Address.ToString().StartsWith("127.") && c.RemoteEndPoint.Address.ToString() != "::1")
                .ToList();

            // Daily log of every new TCP destination, whatever the owner
            foreach (var c in conns) {
                try {
                    string day = DateTime.Now.ToString("yyyy-MM-dd");
                    string dest = c.RemoteEndPoint.ToString();
                    if (!seenToday.Add(day + "|" + dest)) continue;
                    Directory.CreateDirectory(Path.Combine(BaseDir, "ConnLogs"));
                    File.AppendAllLines(Path.Combine(BaseDir, "ConnLogs", "Conn-") + day + ".log",
                        new[] { "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + dest + " " + ResolveOwner(c.RemoteEndPoint.Address.ToString()) });
                } catch { }
            }

            // Speed color thresholds in MB/s (0 = Gray, >0 = Base/Green, Mid = Orange, Hot = Red)
            AlertLevel downLvl = (downStr == "\u25BC 0KB/s") ? AlertLevel.Idle
                : (downMBs >= 80.0 ? AlertLevel.Critical
                : (downMBs >= 35.0 ? AlertLevel.Warning : AlertLevel.Normal));

            AlertLevel upLvl = (upStr == "\u25B2 0KB/s") ? AlertLevel.Idle
                : (upMBs >= 15.0 ? AlertLevel.Critical
                : (upMBs >= 5.0 ? AlertLevel.Warning : AlertLevel.Normal));

            AlertLevel alertLvl = alertCount > 0 ? AlertLevel.Warning : AlertLevel.Normal;

newRadarHeader.Add(new TelemetrySegment(string.Format("{0} | Act:{1} | ", radarTitle, conns.Count), AlertLevel.Normal));
newRadarHeader.Add(new TelemetrySegment(downStr, downLvl));
newRadarHeader.Add(new TelemetrySegment(" ", AlertLevel.Normal));
newRadarHeader.Add(new TelemetrySegment(upStr, upLvl));
newRadarHeader.Add(new TelemetrySegment(string.Format(" | Blk:{0} | ", blockCount), AlertLevel.Normal));
newRadarHeader.Add(new TelemetrySegment(string.Format("Alrt:{0}", alertCount), alertLvl));


            newRadar.Add(new ColoredLine(string.Concat(newRadarHeader.Select(s => s.Text)), AlertLevel.Normal));
            newRadar.Add(new ColoredLine(string.Format("{0,-18} {1,-6} {2,-24} {3}", "REMOTE IP", "PORT", "OWNER / RANGE", "STATE"), AlertLevel.Normal));
            newRadar.Add(new ColoredLine(new string('-', 64), AlertLevel.Normal));

            // Log unknown and known-bad IPs from ALL connections, not just the rows that fit on screen
            foreach (var c in conns) {
                string ip = c.RemoteEndPoint.Address.ToString();
                string owner = ResolveOwner(ip);
                bool isThreat = IsThreat(owner);
                if ((!isThreat && owner != "Unknown (Logged)") || !seenIPs.Add(ip)) continue;
                try { File.AppendAllLines(ipLogPath, new[] { "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + ip + ":" + c.RemoteEndPoint.Port }); } catch { }
                if (isThreat) {
                    string threat = "Connection to known bad range: " + ip + " (" + owner + ")";
                    SaveAlert("[THREAT] " + threat);
                    if (trayIcon != null) trayIcon.ShowBalloonTip(10000, "DesktopHUD warning", threat, ToolTipIcon.Warning);
                }
            }

            var groupedConns = conns
                .GroupBy(c => new { Ip = c.RemoteEndPoint.Address.ToString(), Port = c.RemoteEndPoint.Port, State = c.State })
                .Take(maxRadarLines);

            foreach (var grp in groupedConns) {
                string ip = grp.Key.Ip;
                int count = grp.Count();
                string owner = ResolveOwner(ip);
                bool isUnknown = (owner == "Unknown (Logged)");
                string stateText = count > 1 ? string.Format("{0} (x{1})", grp.Key.State, count) : grp.Key.State.ToString();
                AlertLevel rowLvl = (isUnknown || IsThreat(owner)) ? AlertLevel.Critical : (count >= 10 ? AlertLevel.Warning : AlertLevel.Normal);
                newRadar.Add(new ColoredLine(
                    string.Format("{0,-18} {1,-6} {2,-24} {3}", ip, grp.Key.Port, owner, stateText),
                    rowLvl
                ));

            }

        } catch { }

        try {
            var query = new System.Diagnostics.Eventing.Reader.EventLogQuery("Security", System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[(EventID=5152 or EventID=5157)]]") { ReverseDirection = true };
            using (var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(query)) {
                long newest = lastSecRecId;
                for (int i = 0; i < 2000; i++) {
                    var ev = reader.ReadEvent();
                    if (ev == null) break;
                    long recId = ev.RecordId.HasValue ? ev.RecordId.Value : 0;
                    if (lastSecRecId == 0) { newest = recId; break; }
                    // Newest ID went backwards: the Security log was cleared, so start over
                    if (i == 0 && recId < lastSecRecId) { lastSecRecId = -1; newest = -1; }
                    if (recId <= lastSecRecId) break;
                    if (recId > newest) newest = recId;
                    string app = Path.GetFileName(ev.Properties.Count > 1 ? ev.Properties[1].Value.ToString() : "System");
                string dest = (ev.Properties.Count > 6) ? ev.Properties[5].Value + ":" + ev.Properties[6].Value : "";
                string blockKey = app + " -> " + dest;
                string ipOnly = dest.Contains(":") ? dest.Substring(0, dest.LastIndexOf(':')) : dest;
                bool isLocalNoise = app == "-" ||
                    ipOnly.StartsWith("ff02:", StringComparison.OrdinalIgnoreCase) ||
                    ipOnly.StartsWith("224.0.0.") ||
                    ipOnly.StartsWith("192.168.") ||
                    ipOnly.StartsWith("10.");
                if (!isLocalNoise) {
                    string owner = ResolveOwner(ipOnly);
                    string uniqueKey = app + " -> " + (owner != "Unknown (Logged)" ? owner : ipOnly);
                    if (seenBlocks.Add(uniqueKey)) {
                        blockCount++;
                        PushMatrix("[BLOCK] " + uniqueKey, AlertLevel.Critical);
                    }
                }
                ArchiveBlockEvent(blockKey);
                }
                lastSecRecId = newest;
            }
        } catch { }

        lock (lockObj) {
            telemetrySegments = latestSegments;
            radarHeaderSegments = newRadarHeader;
            radarLines = newRadar;
        }
    }

    Brush PickBrush(AlertLevel level, Brush defaultBrush, Brush warnBrush, Brush critBrush, Brush idleBrush) {
        if (!smartColors) return defaultBrush;
        if (level == AlertLevel.Critical) return critBrush;
        if (level == AlertLevel.Warning) return warnBrush;
        if (level == AlertLevel.Idle) return idleBrush;
        return defaultBrush;
    }

    void DrawOutlinedText(Graphics g, string text, Font font, Brush fg, Brush bg, float x, float y) {
        g.DrawString(text, font, bg, x - 1, y);
        g.DrawString(text, font, bg, x + 1, y);
        g.DrawString(text, font, bg, x, y - 1);
        g.DrawString(text, font, bg, x, y + 1);
        g.DrawString(text, font, fg, x, y);
    }

    void DrawAlignedLine(Graphics g, string text, Font font, Brush fg, Brush bg, bool rightAlign, float padX, float y) {
        float x = padX;
        if (rightAlign) {
            SizeF sz = g.MeasureString(text, font);
            x = Math.Max(padX, this.Width - sz.Width - padX);
        }
        DrawOutlinedText(g, text, font, fg, bg, x, y);
    }

    void DrawAlignedSegments(Graphics g, List<TelemetrySegment> segments, Font font, Brush defaultBrush, Brush warnBrush, Brush critBrush, Brush idleBrush, Brush bg, bool rightAlign, float padX, float y) {
        if (segments == null || segments.Count == 0) return;

        string fullText = string.Concat(segments.Select(s => s.Text));
        float x = padX;
        if (rightAlign) {
            SizeF fullSz = g.MeasureString(fullText, font);
            x = Math.Max(padX, this.Width - fullSz.Width - padX);
        }

        float charWidth = g.MeasureString("MMMMMMMMMM", font).Width / 10f;
        foreach (var seg in segments) {
            Brush b = PickBrush(seg.Level, defaultBrush, warnBrush, critBrush, idleBrush);
            DrawOutlinedText(g, seg.Text, font, b, bg, x, y);
            x += seg.Text.Length * charWidth;
        }
    }

    protected override void OnPaint(PaintEventArgs e) {
        if (!isAfkMode) { PaintHud(e); return; }

        DrawMatrixRain(e.Graphics);

        // All three HUD sections switched off? Show a Matrix-style clock instead of an empty box.
        bool hasContent;
        lock (lockObj) {
            hasContent = (showStats && telemetrySegments.Count > 0) || showRadar || (showMatrix && matrixQueue.Count > 0);
        }
        if (!hasContent) { DrawAfkClock(e.Graphics); return; }

        float dpi = e.Graphics.DpiY / 96f;
        float origScale = hudScale;
        string origHex = textHex;
        string origCorner = corner;
        try {
            hudScale = Math.Min(2.0f, Math.Max(1.35f, origScale * 1.5f));
            textHex = "#00FF41";
            corner = "TopLeft";

            int effectiveChars = (maxLineChars <= 0) ? 180 : Math.Max(86, maxLineChars);
            int baseWidth = 920 + Math.Max(0, (effectiveChars - 86) * 8);
            int boxW = Math.Min(this.Width - 40, (int)(baseWidth * hudScale * dpi));
            int boxH = Math.Min(this.Height - 40, CalculateContentHeight(dpi) + 24);
            int ox = (this.Width - boxW) / 2;
            int oy = (this.Height - boxH) / 2;

            // Re-render the HUD box at most once per second; every other frame just copies it.
            if (hudCache == null || hudCache.Width != boxW || hudCache.Height != boxH || Environment.TickCount - hudCacheTick > 1000) {
                if (hudCache != null) hudCache.Dispose();
                hudCache = new Bitmap(boxW, boxH, PixelFormat.Format32bppPArgb);
                using (Graphics hg = Graphics.FromImage(hudCache)) {
                    using (var back = new SolidBrush(Color.FromArgb(225, 0, 0, 0)))
                        hg.FillRectangle(back, 0, 0, boxW, boxH);
                    using (var pen = new Pen(Color.FromArgb(0, 110, 35)))
                        hg.DrawRectangle(pen, 0, 0, boxW - 1, boxH - 1);
                    hg.TranslateTransform(12, 12);
                    PaintHud(new PaintEventArgs(hg, new Rectangle(0, 0, boxW, boxH)));
                }
                hudCacheTick = Environment.TickCount;
            }
            e.Graphics.DrawImageUnscaled(hudCache, ox, oy);
        } finally {
            hudScale = origScale;
            textHex = origHex;
            corner = origCorner;
        }
    }

    void PaintHud(PaintEventArgs e) {
        if (isPaused) return;
        e.Graphics.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
        float dpi = e.Graphics.DpiY / 96f;
        float y = 2 * hudScale * dpi;
        float padX = 2 * hudScale * dpi;
        bool rightAlign = (corner == "TopRight" || corner == "BottomRight");

        Color mainColor = ColorTranslator.FromHtml(textHex);

        using (var headerFont = new Font(fontName, 9.0f * hudScale, FontStyle.Bold))
        using (var bodyFont = new Font(fontName, 8.5f * hudScale, FontStyle.Regular))
        using (var fgBrush = new SolidBrush(mainColor))
        using (var warnBrush = new SolidBrush(Color.FromArgb(255, 179, 0)))   // Amber Orange (#FFB300)
        using (var critBrush = new SolidBrush(Color.FromArgb(255, 59, 48)))   // Crimson Red (#FF3B30)
        using (var idleBrush = new SolidBrush(Color.FromArgb(140, 140, 140))) // Muted Gray (#8C8C8C)
        using (var outlineBrush = new SolidBrush(Color.FromArgb(5, 5, 5))) {

            lock (lockObj) {
                if (showStats && telemetrySegments.Count > 0) {
                    DrawAlignedSegments(e.Graphics, telemetrySegments, headerFont, fgBrush, warnBrush, critBrush, idleBrush, outlineBrush, rightAlign, padX, y);
                    y += 22f * hudScale * dpi;
                }

                if (showRadar) {
                    for (int i = 0; i < radarLines.Count; i++) {
                        if (i == 0 && radarHeaderSegments.Count > 0) {
                            DrawAlignedSegments(e.Graphics, radarHeaderSegments, headerFont, fgBrush, warnBrush, critBrush, idleBrush, outlineBrush, rightAlign, padX, y);
                        } else {
                            var b = PickBrush(radarLines[i].Level, fgBrush, warnBrush, critBrush, idleBrush);
                            DrawAlignedLine(e.Graphics, radarLines[i].Text, bodyFont, b, outlineBrush, rightAlign, padX, y);
                        }
                        y += 16f * hudScale * dpi;
                    }
                    y += 10f * hudScale * dpi;
                }

                if (showMatrix && matrixQueue.Count > 0) {
                    DrawAlignedLine(e.Graphics, StreamHeader(), headerFont, newItemCount > 0 ? warnBrush : fgBrush, outlineBrush, rightAlign, padX, y);
                    y += 16f * hudScale * dpi;

                    foreach (var line in matrixQueue) {
                        var b = PickBrush(line.Level, fgBrush, warnBrush, critBrush, idleBrush);
                        DrawAlignedLine(e.Graphics, line.Text, bodyFont, b, outlineBrush, rightAlign, padX, y);
                        y += 14f * hudScale * dpi;
                    }
                }
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main() {
        int myPid = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcessesByName("DesktopHUD")) {
            if (p.Id != myPid) { try { p.Kill(); p.WaitForExit(1000); } catch { } }
        }
        foreach (var p in Process.GetProcessesByName("DesktopHUD_v2")) {
            if (p.Id != myPid) { try { p.Kill(); p.WaitForExit(1000); } catch { } }
        }
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.Run(new DesktopHUD());
    }
}


