// Glass Reminders — a small liquid-glass desktop widget for subscriptions and to-dos.
// Built with WPF on .NET Framework 4.x (compiled by build.ps1, no extra installs needed).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;
using SD = System.Drawing;

namespace GlassReminders
{
    // ---------------------------------------------------------------- data
    public class Sub
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public double Price { get; set; }
        public string Currency { get; set; }
        public string Cycle { get; set; }   // Monthly | Yearly | Weekly
        public string Anchor { get; set; }  // yyyy-MM-dd, first/known payment date
    }

    public class Todo
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public bool Done { get; set; }
        public string Due { get; set; }     // yyyy-MM-dd or null
    }

    public class Settings
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public string Tab { get; set; }
        public string LastCurrency { get; set; }
        public string LastNotified { get; set; }
        public bool HideIsland { get; set; }   // old setting (kept so older data.json still loads)
        public bool ShowPill { get; set; }     // keep the resting pill visible; default off = island only when needed
        public bool NoHi { get; set; }         // don't say hi on unlock/wake
        public string IslandTheme { get; set; } // preset name, or "Custom"
        public string ThemeA { get; set; }      // custom gradient colors (#RRGGBB)
        public string ThemeB { get; set; }
        public bool NoDownloads { get; set; }   // don't show browser downloads on the island
        public long ClaudeBudget { get; set; }
        public string IslandPos { get; set; }   // bottom | top | bottom-left | bottom-right | top-left | top-right
        public double IslandGap { get; set; }   // distance from the screen edge  // optional 5-hour token budget for the "left" estimate
        public bool ClipPaused { get; set; }
        public string SenderName { get; set; }
        public string ClipKind { get; set; }
        public Settings() { Left = -99999; Top = -99999; Width = 368; Height = 568; Tab = "subs"; LastCurrency = "$"; }
    }

    public class Data
    {
        public List<Sub> Subs { get; set; }
        public List<Todo> Todos { get; set; }
        public Settings Settings { get; set; }
        public Data() { Subs = new List<Sub>(); Todos = new List<Todo>(); Settings = new Settings(); }
    }

    // ---------------------------------------------------------------- native
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }
        [StructLayout(LayoutKind.Sequential)]
        public struct WCAData { public int Attribute; public IntPtr Data; public int SizeOfData; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int L, R, T, B; }
        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPOS { public IntPtr hwnd; public IntPtr hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        [DllImport("user32.dll")] public static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WCAData data);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);
        [DllImport("user32.dll")] public static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] static extern IntPtr SetWindowLongPtr64(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong")] static extern int SetWindowLong32(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);

        public static void SetOwner(IntPtr h, IntPtr owner)
        {
            if (IntPtr.Size == 8) SetWindowLongPtr64(h, -8, owner); else SetWindowLong32(h, -8, owner.ToInt32());
        }

        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        public const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
    }

    // ---------------------------------------------------------------- app
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            bool fresh;
            using (var mutex = new Mutex(true, "GlassReminders_SingleInstance", out fresh))
            {
                if (!fresh)
                {
                    // Already running: hand the command (e.g. --done "Build finished") to it and exit.
                    if (args.Length > 0) Ipc.Send(args);
                    return;
                }
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                app.Resources = (ResourceDictionary)XamlReader.Parse(Styles.Xaml);
                app.Run(new MainWin(args));
            }
        }
    }

    public partial class MainWin : Window
    {
        const double Radius = 24;
        const double Pad = 14;   // room around the glass for the drop shadow
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "GlassReminders";

        Data data;
        readonly string dataPath;
        readonly JavaScriptSerializer js = new JavaScriptSerializer();
        IntPtr hwnd;
        WF.NotifyIcon tray;
        WF.ToolStripMenuItem trayStartup;
        MenuItem ctxStartup;
        DispatcherTimer saveTimer, tickTimer;
        DateTime lastDay = DateTime.Today;

        // ui
        TextBlock dateText, footerText;
        Button footerBtn, addBtn;
        RadioButton segSubs, segTodo;
        StackPanel list;
        Border formHost;
        Grid subForm, todoForm;
        TextBlock formTitle;
        TextBox sName, sPrice, sCur, sDate, tText, tDue;
        Button sCycle, sSave;
        string editingSubId;

        static readonly Brush TextHi = Br("#FFF4F4F5"), TextMid = Br("#FFA1A1AA"), TextLo = Br("#FF71717A");
        static readonly Brush CardBg = Br("#FF151517"), CardBgHover = Br("#FF1C1C1F"), CardStroke = Br("#FF232326");
        static readonly Brush ErrStroke = Br("#E6FF7A7A"), BoxStroke = Br("#26FFFFFF");

        public MainWin(string[] startArgs)
        {
            dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data.json");
            Load();

            Title = "Glass Reminders";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;   // resizing via our own corner grip (keeps the rounded shape intact)
            AllowsTransparency = true;          // per-pixel alpha: smooth, truly rounded corners
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            MinWidth = 290; MinHeight = 360;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Foreground = TextHi;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            PlaceWindow();
            Content = BuildUI();
            SourceInitialized += OnSourceInitialized;
            SizeChanged += delegate { QueueGlassUpdate(); ScheduleSave(); };
            LocationChanged += delegate { UpdateGlass(); ScheduleSave(); };
            Loaded += delegate { LoadWallpaper(); };
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category == UserPreferenceCategory.Desktop || e.Category == UserPreferenceCategory.General)
                    Dispatcher.BeginInvoke(new Action(() => { wallSig = null; LoadWallpaper(); }));
            };
            SystemEvents.DisplaySettingsChanged += (s, e) => Dispatcher.BeginInvoke(new Action(() => { wallSig = null; LoadWallpaper(); }));
            Closing += delegate { SaveNow(); if (tray != null) { tray.Visible = false; tray.Dispose(); } };
            PreviewKeyDown += OnKey;

            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveNow(); };
            tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            tickTimer.Tick += delegate
            {
                LoadWallpaper();   // cheap unless the wallpaper file changed (slideshows, Spotlight)
                if (DateTime.Today != lastDay) { lastDay = DateTime.Today; Render(); }
                Notify();
            };
            tickTimer.Start();

            InitFeatures(startArgs);
            SetupTray();
            SelectTab(data.Settings.Tab == "todo" || data.Settings.Tab == "clip" ? data.Settings.Tab : "subs");
            Loaded += delegate
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                t.Tick += delegate { t.Stop(); Notify(); };
                t.Start();
            };
        }

        // ------------------------------------------------------------ persistence
        void Load()
        {
            data = null;
            try { if (File.Exists(dataPath)) data = js.Deserialize<Data>(File.ReadAllText(dataPath)); }
            catch
            {
                try { File.Copy(dataPath, dataPath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch { }
            }
            if (data == null) data = new Data();
            if (data.Subs == null) data.Subs = new List<Sub>();
            if (data.Todos == null) data.Todos = new List<Todo>();
            if (data.Settings == null) data.Settings = new Settings();
        }

        void ScheduleSave() { if (saveTimer != null) { saveTimer.Stop(); saveTimer.Start(); } }

        void SaveNow()
        {
            if (WindowState == WindowState.Normal && IsLoaded && !double.IsNaN(Left) && !double.IsNaN(Top))
            {
                data.Settings.Left = Left; data.Settings.Top = Top;
                data.Settings.Width = Width; data.Settings.Height = heightBeforeEditor > 0 ? heightBeforeEditor : Height;
            }
            try
            {
                var tmp = dataPath + ".tmp";
                File.WriteAllText(tmp, js.Serialize(data));
                if (File.Exists(dataPath)) File.Replace(tmp, dataPath, null); else File.Move(tmp, dataPath);
            }
            catch { }
        }

        void PlaceWindow()
        {
            var s = data.Settings;
            Width = s.Width > 0 ? s.Width : 368;
            Height = s.Height > 0 ? s.Height : 568;
            var wa = SystemParameters.WorkArea;
            bool valid = !double.IsNaN(s.Left) && !double.IsNaN(s.Top) && !double.IsInfinity(s.Left) && !double.IsInfinity(s.Top)
                && s.Left > SystemParameters.VirtualScreenLeft - 50
                && s.Top > SystemParameters.VirtualScreenTop - 20
                && s.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80
                && s.Top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;
            if (valid) { Left = s.Left; Top = s.Top; }
            else { Left = wa.Right - Width - 14; Top = wa.Top + 14; }
        }

        // ------------------------------------------------------------ native window setup
        void OnSourceInitialized(object sender, EventArgs e)
        {
            hwnd = new WindowInteropHelper(this).Handle;
            var src = HwndSource.FromHwnd(hwnd);
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            src.AddHook(WndProc);

            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, (ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW);

            // Owned by the desktop window: it lives on the desktop layer and survives "Show desktop".
            IntPtr progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero) Native.SetOwner(hwnd, progman);
            Native.SetWindowPos(hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            clip.Attach(hwnd);
        }

        // ------------------------------------------------------------ glass (blurred wallpaper)
        // The widget always sits on the desktop, so what is "behind" it is the wallpaper.
        // We load the wallpaper, blur it once, and show the exact patch under the widget.
        Border glassBase;
        ImageBrush wallBrush;
        string wallSig;
        System.Drawing.Rectangle monRect;
        double wallScaleX, wallScaleY;
        bool glassQueued;

        void QueueGlassUpdate()
        {
            if (glassQueued) return;
            glassQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { glassQueued = false; UpdateGlass(); }));
        }

        void UpdateGlass()
        {
            if (wallBrush == null || glassBase == null || PresentationSource.FromVisual(glassBase) == null) return;
            var ps = PresentationSource.FromVisual(glassBase);
            double sx = ps.CompositionTarget.TransformToDevice.M11, sy = ps.CompositionTarget.TransformToDevice.M22;
            Point p = glassBase.PointToScreen(new Point(0, 0));
            double w = glassBase.ActualWidth * sx, h = glassBase.ActualHeight * sy;
            var scr = WF.Screen.FromPoint(new SD.Point((int)(p.X + w / 2), (int)(p.Y + h / 2))).Bounds;
            if (scr != monRect) { wallSig = null; LoadWallpaper(); return; }   // moved to another monitor
            wallBrush.Viewbox = new Rect((p.X - monRect.X) * wallScaleX, (p.Y - monRect.Y) * wallScaleY, w * wallScaleX, h * wallScaleY);
        }

        static bool flatDesign = true;   // the old frosted-glass look is switched off

        void LoadWallpaper()
        {
            if (flatDesign || glassBase == null || !IsLoaded) return;
            try
            {
                string path = null, style = "10", tile = "0";
                Color bg = Color.FromRgb(20, 22, 28);
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    if (k != null)
                    {
                        var wp = k.GetValue("WallPaper") as string;
                        if (!string.IsNullOrEmpty(wp) && File.Exists(wp)) path = wp;
                        style = (k.GetValue("WallpaperStyle") as string) ?? "10";
                        tile = (k.GetValue("TileWallpaper") as string) ?? "0";
                    }
                }
                string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (File.Exists(transcoded)) path = transcoded;   // what is actually on screen right now
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors"))
                {
                    var c = k == null ? null : k.GetValue("Background") as string;
                    var a = c == null ? null : c.Split(' ');
                    byte r, g, b;
                    if (a != null && a.Length == 3 && byte.TryParse(a[0], out r) && byte.TryParse(a[1], out g) && byte.TryParse(a[2], out b)) bg = Color.FromRgb(r, g, b);
                }

                if (PresentationSource.FromVisual(glassBase) == null) return;
                Point p = glassBase.PointToScreen(new Point(0, 0));
                var mon = WF.Screen.FromPoint(new SD.Point((int)p.X + 20, (int)p.Y + 20)).Bounds;

                string sig = (path ?? "") + "|" + (path == null ? 0 : File.GetLastWriteTimeUtc(path).Ticks) + "|" + style + tile + "|" + bg + "|" + mon;
                if (sig == wallSig) { UpdateGlass(); return; }
                wallSig = sig;
                monRect = mon;

                int bw = Math.Max(32, mon.Width / 8), bh = Math.Max(32, mon.Height / 8);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, bw, bh));
                    if (path != null)
                    {
                        BitmapSource img;
                        using (var fs = File.OpenRead(path))
                            img = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                        double iw = img.PixelWidth, ih = img.PixelHeight, s;
                        if (style == "2") s = -1;                                         // stretch
                        else if (style == "6") s = Math.Min(bw / iw, bh / ih);            // fit
                        else if (style == "0" && tile != "1") s = bw / (double)mon.Width; // center (actual pixels)
                        else s = Math.Max(bw / iw, bh / ih);                              // fill / span / tile
                        Rect r = s < 0 ? new Rect(0, 0, bw, bh) : new Rect((bw - iw * s) / 2, (bh - ih * s) / 2, iw * s, ih * s);
                        dc.DrawImage(img, r);
                    }
                }
                var rtb = new RenderTargetBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var px = new int[bw * bh];
                rtb.CopyPixels(px, bw * 4, 0);
                Frost(px, bw, bh);
                var wb = new WriteableBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32, null);
                wb.WritePixels(new Int32Rect(0, 0, bw, bh), px, bw * 4, 0);
                wb.Freeze();

                wallBrush = new ImageBrush(wb) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(wallBrush, BitmapScalingMode.HighQuality);
                wallScaleX = bw / (double)mon.Width;
                wallScaleY = bh / (double)mon.Height;
                glassBase.Background = wallBrush;
                UpdateGlass();
            }
            catch { /* keep the fallback gradient */ }
        }

        // Heavy blur (3 box passes) + a little extra saturation/brightness, like frosted glass.
        static void Frost(int[] px, int w, int h)
        {
            var tmp = new int[px.Length];
            for (int pass = 0; pass < 3; pass++) { BoxBlur(px, tmp, w, h, 3, true); BoxBlur(tmp, px, w, h, 3, false); }
            for (int i = 0; i < px.Length; i++)
            {
                int c = px[i];
                double r = (c >> 16) & 255, g = (c >> 8) & 255, b = c & 255;
                double l = 0.299 * r + 0.587 * g + 0.114 * b;
                r = l + (r - l) * 1.35 + 6; g = l + (g - l) * 1.35 + 6; b = l + (b - l) * 1.35 + 6;
                px[i] = unchecked((int)0xFF000000) | (Clamp(r) << 16) | (Clamp(g) << 8) | Clamp(b);
            }
        }

        static int Clamp(double v) { return v < 0 ? 0 : v > 255 ? 255 : (int)v; }

        static void BoxBlur(int[] src, int[] dst, int w, int h, int rad, bool horizontal)
        {
            int n = 2 * rad + 1;
            int outer = horizontal ? h : w, inner = horizontal ? w : h;
            for (int o = 0; o < outer; o++)
            {
                for (int i = 0; i < inner; i++)
                {
                    int sr = 0, sg = 0, sb = 0;
                    for (int k = -rad; k <= rad; k++)
                    {
                        int j = Math.Min(inner - 1, Math.Max(0, i + k));
                        int c = horizontal ? src[o * w + j] : src[j * w + o];
                        sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255;
                    }
                    int idx = horizontal ? o * w + i : i * w + o;
                    dst[idx] = unchecked((int)0xFF000000) | ((sr / n) << 16) | ((sg / n) << 8) | (sb / n);
                }
            }
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            const int WM_WINDOWPOSCHANGING = 0x0046;
            if (msg == WM_WINDOWPOSCHANGING)
            {
                var wp = (Native.WINDOWPOS)Marshal.PtrToStructure(l, typeof(Native.WINDOWPOS));
                if ((wp.flags & Native.SWP_NOZORDER) == 0)
                {
                    wp.hwndInsertAfter = Native.HWND_BOTTOM;   // always stay behind normal windows
                    Marshal.StructureToPtr(wp, l, false);
                }
            }
            return IntPtr.Zero;
        }

        // ------------------------------------------------------------ tray + menu
        void SetupTray()
        {
            tray = new WF.NotifyIcon { Icon = MakeIcon(), Text = "Glass Reminders", Visible = true };
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("Move widget to top-right", null, delegate { ResetPosition(); });
            trayStartup = new WF.ToolStripMenuItem("Start with Windows") { CheckOnClick = false };
            trayStartup.Click += delegate { ToggleStartup(); };
            menu.Items.Add(trayStartup);
            var trayIsland = new WF.ToolStripMenuItem("Keep the island pill visible");
            trayIsland.Click += delegate { SetIslandResting(!data.Settings.ShowPill); };
            menu.Items.Add(trayIsland);
            menu.Items.Add("Test the island", null, delegate { island.Done("Test task"); });
            menu.Items.Add("Settings…", null, delegate { SelectTab("settings"); });
            menu.Opening += delegate { trayIsland.Checked = data.Settings.ShowPill; };
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Close(); });
            menu.Opening += delegate { trayStartup.Checked = IsStartup(); };
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == WF.MouseButtons.Left) { Activate(); } };
        }

        ContextMenu BuildContextMenu()
        {
            var cm = new ContextMenu();
            var reset = new MenuItem { Header = "Move widget to top-right" };
            reset.Click += delegate { ResetPosition(); };
            ctxStartup = new MenuItem { Header = "Start with Windows", IsCheckable = true };
            ctxStartup.Click += delegate { ToggleStartup(); };
            var exit = new MenuItem { Header = "Exit" };
            exit.Click += delegate { Close(); };
            cm.Items.Add(reset); cm.Items.Add(ctxStartup); cm.Items.Add(new Separator()); cm.Items.Add(exit);
            cm.Opened += delegate { ctxStartup.IsChecked = IsStartup(); };
            return cm;
        }

        void ResetPosition()
        {
            var wa = SystemParameters.WorkArea;
            Width = 368; Height = 568;
            Left = wa.Right - Width - 14; Top = wa.Top + 14;
            ScheduleSave();
        }

        static string ExePath { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }

        bool IsStartup()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) { return k != null && k.GetValue(RunName) != null; } }
            catch { return false; }
        }

        void ToggleStartup()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (k.GetValue(RunName) != null) k.DeleteValue(RunName, false);
                    else k.SetValue(RunName, "\"" + ExePath + "\"");
                }
            }
            catch { }
            if (ctxStartup != null) ctxStartup.IsChecked = IsStartup();
        }

        static SD.Icon MakeIcon()
        {
            var bmp = new SD.Bitmap(32, 32);
            using (var g = SD.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                using (var br = new SD.Drawing2D.LinearGradientBrush(new SD.Rectangle(0, 0, 32, 32),
                    SD.Color.FromArgb(255, 150, 200, 255), SD.Color.FromArgb(255, 125, 110, 255), 45f))
                    g.FillEllipse(br, 1, 1, 30, 30);
                using (var p = new SD.Pen(SD.Color.White, 3.2f))
                {
                    p.StartCap = SD.Drawing2D.LineCap.Round; p.EndCap = SD.Drawing2D.LineCap.Round; p.LineJoin = SD.Drawing2D.LineJoin.Round;
                    g.DrawLines(p, new[] { new SD.Point(9, 16), new SD.Point(14, 21), new SD.Point(23, 11) });
                }
            }
            return SD.Icon.FromHandle(bmp.GetHicon());
        }

        void Notify()
        {
            string today = DateTime.Today.ToString("yyyy-MM-dd");
            if (data.Settings.LastNotified == today || tray == null) return;
            var msgs = new List<IslandMsg>();
            var sub = Color.FromRgb(140, 160, 255);
            foreach (var s in data.Subs)
            {
                int d = (NextDate(s) - DateTime.Today).Days;
                if (d == 0 || d == 1)
                    msgs.Add(new IslandMsg { Title = s.Name + " renews " + (d == 0 ? "today" : "tomorrow"), Body = Money(s.Price, s.Currency) + " · " + (s.Cycle ?? "Monthly"), Source = "Subscription", Glyph = "", Accent = sub, OnClick = () => SelectTab("subs") });
            }
            foreach (var t in data.Todos.Where(x => !x.Done && x.Due != null))
            {
                DateTime due;
                if (!TryIso(t.Due, out due) || due > DateTime.Today) continue;
                msgs.Add(new IslandMsg { Title = t.Text, Body = due == DateTime.Today ? "Due today" : "Overdue since " + due.ToString("d MMM"), Source = "To-do", Glyph = "", Accent = due == DateTime.Today ? Color.FromRgb(255, 181, 71) : Color.FromRgb(255, 107, 107), OnClick = () => SelectTab("todo") });
            }
            data.Settings.LastNotified = today;
            ScheduleSave();
            foreach (var m in msgs.Take(5)) island.Show(m);
            if (msgs.Count > 5) island.Show(new IslandMsg { Title = "+" + (msgs.Count - 5) + " more reminders", Source = "Reminders", Glyph = "", OnClick = () => Activate() });
        }

        // ------------------------------------------------------------ UI
        UIElement BuildUI()
        {
            var frame = new Grid();
            var m = new Thickness(Pad);
            // Flat dark design: one solid near-black surface, a thin border and a soft shadow. No glass, glow or gradients.
            frame.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Radius), Margin = m, Background = Br("#FF0A0A0B"),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Direction = 270, Opacity = 0.45, Color = Colors.Black }
            });
            glassBase = new Border { CornerRadius = new CornerRadius(Radius), Margin = m, Background = Br("#FF0A0A0B") };
            frame.Children.Add(glassBase);

            var outer = new Border
            {
                Margin = m,
                CornerRadius = new CornerRadius(Radius),
                BorderThickness = new Thickness(1),
                BorderBrush = Br("#FF222225"),
                Background = Brushes.Transparent,
            };
            var layers = new Grid();
            outer.Child = layers;

            // resize grip in the bottom-right corner
            var grip = new Thumb
            {
                Style = (Style)Application.Current.Resources["Grip"],
                Width = 18, Height = 18, Cursor = Cursors.SizeNWSE,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5, 5), ToolTip = "Drag to resize"
            };
            grip.DragDelta += (s, e) =>
            {
                Width = Math.Max(MinWidth, Width + e.HorizontalChange);
                Height = Math.Max(MinHeight, Height + e.VerticalChange);
            };
            Panel.SetZIndex(grip, 10);

            var root = new Grid { Margin = new Thickness(16, 14, 16, 14) };
            for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            layers.Children.Add(root);

            // header ---------------------------------------------------------
            var header = new Grid { Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = "Reminders", FontSize = 21, FontWeight = FontWeights.SemiBold, Foreground = TextHi, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") });
            dateText = new TextBlock { FontSize = 12, Foreground = TextMid, Margin = new Thickness(0, 1, 0, 0) };
            titles.Children.Add(dateText);
            header.Children.Add(titles);
            addBtn = IconButton("", "Add", 34);
            addBtn.VerticalAlignment = VerticalAlignment.Center;
            addBtn.Click += delegate { if (formHost.Visibility == Visibility.Visible) HideForm(); else OpenForm(null); };
            gearBtn = IconButton("", "Settings & privacy", 34);
            gearBtn.VerticalAlignment = VerticalAlignment.Center;
            gearBtn.Margin = new Thickness(0, 0, 6, 0);
            gearBtn.Click += delegate { SelectTab(tab == "settings" ? (prevTab ?? "subs") : "settings"); };
            var hdrBtns = new StackPanel { Orientation = Orientation.Horizontal };
            hdrBtns.Children.Add(gearBtn); hdrBtns.Children.Add(addBtn);
            Grid.SetColumn(hdrBtns, 1);
            header.Children.Add(hdrBtns);
            header.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource is Button) return; try { DragMove(); } catch { } SaveNow(); };
            header.ContextMenu = BuildContextMenu();
            root.Children.Add(header);

            // segmented control ---------------------------------------------
            var segWrap = new Border
            {
                CornerRadius = new CornerRadius(12), Background = Br("#FF121214"), BorderBrush = Br("#FF1F1F22"),
                BorderThickness = new Thickness(1), Padding = new Thickness(3), Margin = new Thickness(0, 12, 0, 0)
            };
            var seg = new UniformGrid { Columns = 3, Rows = 1 };
            segSubs = new RadioButton { Style = (Style)Application.Current.Resources["Seg"], GroupName = "tab" };
            segTodo = new RadioButton { Style = (Style)Application.Current.Resources["Seg"], GroupName = "tab" };
            segClip = new RadioButton { Style = (Style)Application.Current.Resources["Seg"], GroupName = "tab" };
            segSubs.Checked += delegate { SelectTab("subs"); };
            segTodo.Checked += delegate { SelectTab("todo"); };
            segClip.Checked += delegate { SelectTab("clip"); };
            seg.Children.Add(segSubs); seg.Children.Add(segTodo); seg.Children.Add(segClip);
            segWrap.Child = seg;
            Grid.SetRow(segWrap, 1);
            root.Children.Add(segWrap);

            // list -----------------------------------------------------------
            list = new StackPanel();
            scroll = new ScrollViewer
            {
                Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                Margin = new Thickness(0, 10, 0, 0), Focusable = false, PanningMode = PanningMode.VerticalOnly
            };
            Grid.SetRow(scroll, 2);
            root.Children.Add(scroll);

            // form -----------------------------------------------------------
            formHost = new Border
            {
                CornerRadius = new CornerRadius(16), Background = Br("#FF111113"), BorderBrush = Br("#FF232326"),
                BorderThickness = new Thickness(1), Padding = new Thickness(10), Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed
            };
            var formStack = new StackPanel();
            formTitle = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = TextMid, Margin = new Thickness(2, 0, 0, 8) };
            formStack.Children.Add(formTitle);
            subForm = BuildSubForm();
            todoForm = BuildTodoForm();
            clipForm = BuildClipForm();
            formStack.Children.Add(subForm);
            formStack.Children.Add(todoForm);
            formStack.Children.Add(clipForm);
            formHost.Child = formStack;
            Grid.SetRow(formHost, 3);
            root.Children.Add(formHost);

            // footer ---------------------------------------------------------
            var footer = new Grid { Margin = new Thickness(2, 10, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition());
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footerText = new TextBlock { FontSize = 12, Foreground = TextMid, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            footerBtn = new Button { Style = (Style)Application.Current.Resources["GlassBtn"], Content = "Clear done", Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5 };
            footerBtn.Click += delegate
            {
                if (tab == "clip") { clip.Clear(); FooterNote("History cleared"); }
                else { data.Todos.RemoveAll(t => t.Done); Changed(); }
            };
            footerBtn2 = new Button { Style = (Style)Application.Current.Resources["GlassBtn"], Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0), Visibility = Visibility.Collapsed };
            footerBtn2.Click += delegate { clip.Paused = !clip.Paused; data.Settings.ClipPaused = clip.Paused; ScheduleSave(); Render(); };
            var fbtns = new StackPanel { Orientation = Orientation.Horizontal };
            fbtns.Children.Add(footerBtn2); fbtns.Children.Add(footerBtn);
            Grid.SetColumn(fbtns, 1);
            footer.Children.Add(footerText);
            footer.Children.Add(fbtns);
            Grid.SetRow(footer, 4);
            root.Children.Add(footer);
            layers.Children.Add(grip);

            frame.Children.Add(outer);
            return frame;
        }

        Grid BuildSubForm()
        {
            var g = new Grid();
            for (int i = 0; i < 4; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sName = Box("Name — e.g. Netflix");
            g.Children.Add(sName);

            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            sCur = Box("$");
            sCur.ToolTip = "Currency symbol, e.g. $, Rs, €";
            sPrice = Box("Price");
            sPrice.Margin = new Thickness(6, 0, 6, 0);
            sCycle = new Button { Style = (Style)Application.Current.Resources["GlassBtn"], Content = "Monthly", Padding = new Thickness(6, 7, 6, 7), ToolTip = "Click to change billing cycle" };
            sCycle.Click += delegate
            {
                string c = (string)sCycle.Content;
                sCycle.Content = c == "Monthly" ? "Yearly" : c == "Yearly" ? "Weekly" : "Monthly";
            };
            Grid.SetColumn(sPrice, 1); Grid.SetColumn(sCycle, 2);
            row.Children.Add(sCur); row.Children.Add(sPrice); row.Children.Add(sCycle);
            Grid.SetRow(row, 1);
            g.Children.Add(row);

            sDate = Box("Next payment — e.g. 5, 12 Dec, 2026-12-12");
            sDate.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(sDate, 2);
            g.Children.Add(sDate);

            var btns = FormButtons(out sSave, SubmitSub);
            Grid.SetRow(btns, 3);
            g.Children.Add(btns);
            return g;
        }

        Grid BuildTodoForm()
        {
            var g = new Grid();
            for (int i = 0; i < 3; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tText = Box("What do you need to do?");
            g.Children.Add(tText);
            tDue = Box("Due (optional) — e.g. today, Fri 28, 3 Dec");
            tDue.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(tDue, 1);
            g.Children.Add(tDue);
            Button save;
            var btns = FormButtons(out save, SubmitTodo);
            save.Content = "Add";
            Grid.SetRow(btns, 2);
            g.Children.Add(btns);
            return g;
        }

        StackPanel FormButtons(out Button save, Action onSave)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var cancel = new Button { Style = (Style)Application.Current.Resources["GlassBtn"], Content = "Cancel", Margin = new Thickness(0, 0, 6, 0) };
            cancel.Click += delegate { HideForm(); };
            save = new Button { Style = (Style)Application.Current.Resources["PrimaryBtn"], Content = "Add" };
            save.Click += delegate { onSave(); };
            p.Children.Add(cancel); p.Children.Add(save);
            return p;
        }

        TextBox Box(string placeholder)
        {
            var b = new TextBox { Style = (Style)Application.Current.Resources["GlassBox"], Tag = placeholder };
            b.TextChanged += delegate { b.ClearValue(Control.BorderBrushProperty); };
            return b;
        }

        Button IconButton(string glyph, string tip, double size)
        {
            return new Button
            {
                Style = (Style)Application.Current.Resources["IconBtn"],
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size * 0.38, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Width = size, Height = size, ToolTip = tip
            };
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (formHost.Visibility != Visibility.Visible) return;
            if (e.Key == Key.Escape) { HideForm(); e.Handled = true; }
            else if (clipForm.Visibility == Visibility.Visible) return;   // Enter = new line in the letter editor
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is TextBox)
            {
                if (subForm.Visibility == Visibility.Visible) SubmitSub(); else SubmitTodo();
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------ tabs + forms
        string tab = "subs";

        void SelectTab(string t)
        {
            if (t == "settings" && tab != "settings") prevTab = tab;
            tab = t;
            if (t != "settings") data.Settings.Tab = t;
            if (t == "subs" && segSubs.IsChecked != true) segSubs.IsChecked = true;
            if (t == "todo" && segTodo.IsChecked != true) segTodo.IsChecked = true;
            if (t == "clip" && segClip.IsChecked != true) segClip.IsChecked = true;
            if (t == "settings") { segSubs.IsChecked = false; segTodo.IsChecked = false; segClip.IsChecked = false; }
            addBtn.Visibility = t == "subs" || t == "todo" ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)gearBtn.Content).Text = t == "settings" ? "" : "";
            gearBtn.ToolTip = t == "settings" ? "Close settings" : "Settings & privacy";
            HideForm();
            Render();
            ScheduleSave();
        }

        void OpenForm(Sub edit)
        {
            formHost.Visibility = Visibility.Visible;
            clipForm.Visibility = Visibility.Collapsed;
            scroll.Visibility = Visibility.Visible;
            ((TextBlock)addBtn.Content).Text = "";
            if (tab == "subs")
            {
                subForm.Visibility = Visibility.Visible; todoForm.Visibility = Visibility.Collapsed;
                editingSubId = edit == null ? null : edit.Id;
                formTitle.Text = edit == null ? "NEW SUBSCRIPTION" : "EDIT SUBSCRIPTION";
                sSave.Content = edit == null ? "Add" : "Save";
                sName.Text = edit == null ? "" : edit.Name;
                sPrice.Text = edit == null ? "" : edit.Price.ToString("0.##", CultureInfo.InvariantCulture);
                sCur.Text = edit == null ? (data.Settings.LastCurrency ?? "$") : (edit.Currency ?? "");
                sCycle.Content = edit == null ? "Monthly" : (edit.Cycle ?? "Monthly");
                sDate.Text = edit == null ? "" : NextDate(edit).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
                foreach (var b in new[] { sName, sPrice, sCur, sDate }) b.ClearValue(Control.BorderBrushProperty);
                sName.Focus();
            }
            else
            {
                todoForm.Visibility = Visibility.Visible; subForm.Visibility = Visibility.Collapsed;
                formTitle.Text = "NEW TO-DO";
                tText.Text = ""; tDue.Text = "";
                tText.ClearValue(Control.BorderBrushProperty); tDue.ClearValue(Control.BorderBrushProperty);
                tText.Focus();
            }
        }

        void HideForm()
        {
            if (formHost == null) return;
            formHost.Visibility = Visibility.Collapsed;
            if (scroll != null) scroll.Visibility = Visibility.Visible;
            if (clipForm != null && clipForm.Visibility == Visibility.Visible) { clipForm.Visibility = Visibility.Collapsed; RestoreEditorHeight(); }
            editingSubId = null;
            ((TextBlock)addBtn.Content).Text = "";
        }

        void SubmitSub()
        {
            bool ok = true;
            string name = sName.Text.Trim();
            if (name.Length == 0) { sName.BorderBrush = ErrStroke; ok = false; }
            double price;
            if (!TryMoney(sPrice.Text, out price)) { sPrice.BorderBrush = ErrStroke; ok = false; }
            DateTime date;
            if (!ParseDate(sDate.Text, out date)) { sDate.BorderBrush = ErrStroke; ok = false; }
            if (!ok) return;

            Sub s = editingSubId == null ? null : data.Subs.FirstOrDefault(x => x.Id == editingSubId);
            if (s == null) { s = new Sub { Id = Guid.NewGuid().ToString("N") }; data.Subs.Add(s); }
            s.Name = name; s.Price = price; s.Currency = sCur.Text.Trim();
            s.Cycle = (string)sCycle.Content; s.Anchor = date.ToString("yyyy-MM-dd");
            data.Settings.LastCurrency = s.Currency;
            HideForm();
            Changed();
        }

        void SubmitTodo()
        {
            string text = tText.Text.Trim();
            if (text.Length == 0) { tText.BorderBrush = ErrStroke; return; }
            string due = null;
            if (tDue.Text.Trim().Length > 0)
            {
                DateTime d;
                if (!ParseDate(tDue.Text, out d)) { tDue.BorderBrush = ErrStroke; return; }
                due = d.ToString("yyyy-MM-dd");
            }
            data.Todos.Add(new Todo { Id = Guid.NewGuid().ToString("N"), Text = text, Due = due });
            tText.Text = ""; tDue.Text = "";
            tText.Focus();   // keep the form open so several to-dos can be added quickly
            Changed();
        }

        void Changed() { Render(); ScheduleSave(); }

        // ------------------------------------------------------------ render
        void Render()
        {
            if (list == null) return;
            dateText.Text = DateTime.Today.ToString("dddd, d MMMM", CultureInfo.CurrentCulture);
            int soon = data.Subs.Count(s => (NextDate(s) - DateTime.Today).Days <= 3);
            int open = data.Todos.Count(t => !t.Done);
            segSubs.Content = SegLabel("Subs", data.Subs.Count, soon > 0);
            segTodo.Content = SegLabel("To-do", open, data.Todos.Any(t => !t.Done && IsDueOrOver(t)));
            segClip.Content = SegLabel("Clipboard", 0, false);
            list.Children.Clear();
            footerBtn2.Visibility = Visibility.Collapsed;
            footerBtn.Content = "Clear done";

            if (tab == "clip") RenderClip();
            else if (tab == "settings") RenderSettings();
            else if (tab == "subs")
            {
                var items = data.Subs.OrderBy(s => NextDate(s)).ThenBy(s => s.Name).ToList();
                if (items.Count == 0) list.Children.Add(Empty("", "No subscriptions yet", "Tap + to add Netflix, Spotify, iCloud…"));
                foreach (var s in items) list.Children.Add(SubCard(s));
                footerBtn.Visibility = Visibility.Collapsed;
                footerText.Text = items.Count == 0 ? "" : MonthlyTotals();
            }
            else
            {
                var items = data.Todos
                    .OrderBy(t => t.Done)
                    .ThenBy(t => { DateTime d; return TryIso(t.Due, out d) ? d : DateTime.MaxValue; })
                    .ToList();
                if (items.Count == 0) list.Children.Add(Empty("", "All clear", "Tap + to add something to do"));
                foreach (var t in items) list.Children.Add(TodoCard(t));
                int done = data.Todos.Count(t => t.Done);
                footerBtn.Visibility = done > 0 ? Visibility.Visible : Visibility.Collapsed;
                footerText.Text = items.Count == 0 ? "" : open == 0 ? "Everything done" : open + (open == 1 ? " thing left" : " things left");
            }
        }

        object SegLabel(string text, int count, bool alert)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            if (count > 0)
            {
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(6, 0, 0, 0),
                    Background = alert ? Br("#55FF8A6B") : Br("#26FFFFFF"), VerticalAlignment = VerticalAlignment.Center
                };
                badge.Child = new TextBlock { Text = count.ToString(), FontSize = 11, Foreground = TextHi };
                p.Children.Add(badge);
            }
            return p;
        }

        UIElement Empty(string glyph, string title, string sub)
        {
            var p = new StackPanel { Margin = new Thickness(0, 40, 0, 20), HorizontalAlignment = HorizontalAlignment.Center };
            p.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 28, Foreground = TextLo, HorizontalAlignment = HorizontalAlignment.Center });
            p.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = TextMid, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 2) });
            p.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = TextLo, HorizontalAlignment = HorizontalAlignment.Center });
            return p;
        }

        Border Card(out Grid g, out Button del)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(14), Background = CardBg, BorderBrush = CardStroke, BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 9, 8, 9), Margin = new Thickness(0, 0, 0, 7)
            };
            g = new Grid();
            card.Child = g;
            var d = IconButton("", "Delete", 24);
            ((TextBlock)d.Content).FontSize = 9;
            d.VerticalAlignment = VerticalAlignment.Center;
            d.Margin = new Thickness(6, 0, 0, 0);
            d.Opacity = 0;
            card.MouseEnter += delegate { card.Background = CardBgHover; d.Opacity = 1; };
            card.MouseLeave += delegate { card.Background = CardBg; d.Opacity = 0; };
            del = d;
            return card;
        }

        UIElement SubCard(Sub s)
        {
            Grid g; Button del;
            var card = Card(out g, out del);
            card.Cursor = Cursors.Hand;
            card.ToolTip = "Click to edit";
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // monogram
            Color c1, c2; NameColors(s.Name, out c1, out c2);
            var mono = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(Color.FromRgb(c1.R, c1.G, c1.B)), BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = (s.Name ?? "?").Substring(0, Math.Min(1, (s.Name ?? "?").Length)).ToUpper(), FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            g.Children.Add(mono);

            DateTime next = NextDate(s);
            int days = (next - DateTime.Today).Days;
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = s.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = TextHi, TextTrimming = TextTrimming.CharacterEllipsis });
            mid.Children.Add(new TextBlock { Text = (s.Cycle ?? "Monthly") + " · " + next.ToString("d MMM", CultureInfo.CurrentCulture), FontSize = 11.5, Foreground = TextMid, Margin = new Thickness(0, 1, 0, 0) });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(new TextBlock { Text = Money(s.Price, s.Currency), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = TextHi, HorizontalAlignment = HorizontalAlignment.Right });
            right.Children.Add(Pill(days == 0 ? "Today" : days == 1 ? "Tomorrow" : "in " + days + " days", days <= 1 ? 2 : days <= 7 ? 1 : 0));
            Grid.SetColumn(right, 2);
            g.Children.Add(right);

            Grid.SetColumn(del, 3);
            del.Click += delegate { data.Subs.Remove(s); if (editingSubId == s.Id) HideForm(); Changed(); };
            g.Children.Add(del);

            card.MouseLeftButtonUp += delegate { OpenForm(s); };
            return card;
        }

        UIElement TodoCard(Todo t)
        {
            Grid g; Button del;
            var card = Card(out g, out del);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chk = new CheckBox { Style = (Style)Application.Current.Resources["Round"], IsChecked = t.Done, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
            chk.Click += delegate { t.Done = chk.IsChecked == true; Changed(); };
            g.Children.Add(chk);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var txt = new TextBlock { Text = t.Text, FontSize = 13.5, Foreground = t.Done ? TextLo : TextHi, TextWrapping = TextWrapping.Wrap };
            if (t.Done) txt.TextDecorations = TextDecorations.Strikethrough;
            mid.Children.Add(txt);
            DateTime due;
            if (TryIso(t.Due, out due) && !t.Done)
            {
                int d = (due - DateTime.Today).Days;
                string label = d < 0 ? "Overdue · " + due.ToString("d MMM") : d == 0 ? "Due today" : d == 1 ? "Due tomorrow" : "Due " + due.ToString(d < 7 ? "dddd" : "d MMM");
                var pill = Pill(label, d <= 0 ? 2 : d <= 2 ? 1 : 0);
                pill.HorizontalAlignment = HorizontalAlignment.Left;
                pill.Margin = new Thickness(0, 4, 0, 0);
                mid.Children.Add(pill);
            }
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            Grid.SetColumn(del, 2);
            del.Click += delegate { data.Todos.Remove(t); Changed(); };
            g.Children.Add(del);
            return card;
        }

        Border Pill(string text, int level)
        {
            string bg = level == 2 ? "#40FF6B6B" : level == 1 ? "#3DFFB547" : "#1FFFFFFF";
            string fg = level == 2 ? "#FFFFB3B3" : level == 1 ? "#FFFFDDA0" : "#C8FFFFFF";
            return new Border
            {
                CornerRadius = new CornerRadius(8), Background = Br(bg), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 3, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock { Text = text, FontSize = 11, Foreground = Br(fg), FontWeight = FontWeights.SemiBold }
            };
        }

        string MonthlyTotals()
        {
            var totals = new Dictionary<string, double>();
            foreach (var s in data.Subs)
            {
                double m = s.Cycle == "Yearly" ? s.Price / 12 : s.Cycle == "Weekly" ? s.Price * 52 / 12 : s.Price;
                string cur = s.Currency ?? "";
                double cur0; totals.TryGetValue(cur, out cur0);
                totals[cur] = cur0 + m;
            }
            return "≈ " + string.Join("  ·  ", totals.Select(kv => Money(kv.Value, kv.Key))) + " / month";
        }

        // ------------------------------------------------------------ helpers
        static DateTime NextDate(Sub s)
        {
            DateTime a;
            if (!TryIso(s.Anchor, out a)) return DateTime.Today;
            DateTime today = DateTime.Today, n = a;
            int k = 0;
            while (n < today && k < 5000)
            {
                k++;
                n = s.Cycle == "Yearly" ? a.AddYears(k) : s.Cycle == "Weekly" ? a.AddDays(7 * k) : a.AddMonths(k);
            }
            return n;
        }

        static bool IsDueOrOver(Todo t)
        {
            DateTime d;
            return TryIso(t.Due, out d) && d <= DateTime.Today;
        }

        static bool TryIso(string s, out DateTime d)
        {
            return DateTime.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }

        static bool TryMoney(string s, out double v)
        {
            s = new string((s ?? "").Where(ch => char.IsDigit(ch) || ch == '.' || ch == ',').ToArray());
            if (s.Contains('.') ) s = s.Replace(",", "");
            else if (s.Count(ch => ch == ',') == 1 && s.Length - s.IndexOf(',') <= 3) s = s.Replace(',', '.');
            else s = s.Replace(",", "");
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0;
        }

        static string Money(double v, string cur)
        {
            cur = (cur ?? "").Trim();
            string n = Math.Abs(v % 1) < 0.005 ? v.ToString("#,0", CultureInfo.InvariantCulture) : v.ToString("#,0.00", CultureInfo.InvariantCulture);
            if (cur.Length == 0) return n;
            return cur.Length == 1 ? cur + n : cur + " " + n;
        }

        static DateTime SafeDay(int y, int m, int d) { return new DateTime(y, m, Math.Min(d, DateTime.DaysInMonth(y, m))); }

        // Accepts: today, tomorrow, weekday names, "5" (next 5th), "12 Dec", "Dec 12", "2026-12-12", "12/12/2026"...
        static bool ParseDate(string s, out DateTime d)
        {
            DateTime today = DateTime.Today;
            d = today;
            s = System.Text.RegularExpressions.Regex.Replace((s ?? "").Trim(), @"(\d)(st|nd|rd|th)\b", "$1",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (s.Length == 0) return false;
            string l = s.ToLowerInvariant();
            if (l == "today") return true;
            if (l == "tomorrow" || l == "tmr" || l == "tmrw") { d = today.AddDays(1); return true; }

            string[] parts = l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < 7; i++)
            {
                var dow = (DayOfWeek)i;
                string full = CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(dow).ToLowerInvariant();
                if (parts.Length >= 1 && parts[0].Length >= 3 && full.StartsWith(parts[0]))
                {
                    if (parts.Length == 1)
                    {
                        int add = ((int)dow - (int)today.DayOfWeek + 7) % 7;
                        d = today.AddDays(add == 0 ? 7 : add);
                        return true;
                    }
                    s = string.Join(" ", parts.Skip(1)); l = s;   // "Fri 28" -> "28"
                }
            }

            int n;
            if (int.TryParse(s, out n) && n >= 1 && n <= 31)
            {
                DateTime c = SafeDay(today.Year, today.Month, n);
                if (c < today) { var nm = today.AddMonths(1); c = SafeDay(nm.Year, nm.Month, n); }
                d = c; return true;
            }
            var ci = CultureInfo.InvariantCulture;
            var st = DateTimeStyles.AllowWhiteSpaces;
            string[] withYear = { "yyyy-MM-dd", "yyyy-M-d", "d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d MMM, yyyy" };
            string[] noYear = { "d MMM", "d MMMM", "MMM d", "MMMM d", "d/M", "d-M", "d.M" };
            if (DateTime.TryParseExact(s, withYear, ci, st, out d)) return true;
            DateTime tmp;
            if (DateTime.TryParseExact(s, noYear, ci, st, out tmp))
            {
                d = SafeDay(today.Year, tmp.Month, tmp.Day);
                if (d < today) d = SafeDay(today.Year + 1, tmp.Month, tmp.Day);
                return true;
            }
            if (DateTime.TryParse(s, CultureInfo.CurrentCulture, st, out d)) { d = d.Date; return true; }
            return false;
        }

        static void NameColors(string name, out Color a, out Color b)
        {
            int h = 0;
            foreach (char ch in (name ?? "").ToLowerInvariant()) h = h * 31 + ch;
            double hue = Math.Abs(h % 360);
            a = Hsv(hue, 0.55, 0.95);
            b = Hsv((hue + 40) % 360, 0.65, 0.75);
        }

        static Color Hsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromArgb(230, (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
        }

        static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static Brush Br(string hex) { var b = new SolidColorBrush(C(hex)); b.Freeze(); return b; }

        static LinearGradientBrush Lin(double x1, double y1, double x2, double y2, params object[] stops)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) };
            for (int i = 0; i + 1 < stops.Length; i += 2) g.GradientStops.Add(new GradientStop(C((string)stops[i]), Convert.ToDouble(stops[i + 1])));
            return g;
        }
    }

    // ---------------------------------------------------------------- control styles
    static class Styles
    {
        public const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <!-- the one accent colour (changed in Settings > Island style) -->
  <SolidColorBrush x:Key='AccentFill' Color='#FF8B5CF6'/>

  <Style x:Key='GlassBtn' TargetType='Button'>
    <Setter Property='Foreground' Value='#FFF4F4F5'/>
    <Setter Property='Background' Value='#FF1C1C1F'/>
    <Setter Property='BorderBrush' Value='#FF2A2A2E'/>
    <Setter Property='Padding' Value='14,6'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid>
            <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='10'/>
            <Border x:Name='hl' Background='#00FFFFFF' CornerRadius='10'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hl' Property='Background' Value='#14FFFFFF'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='hl' Property='Background' Value='#22000000'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='PrimaryBtn' TargetType='Button' BasedOn='{StaticResource GlassBtn}'>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Foreground' Value='White'/>
    <Setter Property='BorderBrush' Value='{DynamicResource AccentFill}'/>
    <Setter Property='Background' Value='{DynamicResource AccentFill}'/>
  </Style>

  <Style x:Key='IconBtn' TargetType='Button'>
    <Setter Property='Foreground' Value='#FFF4F4F5'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid>
            <Ellipse x:Name='bg' Fill='#FF1C1C1F' Stroke='#FF2A2A2E' StrokeThickness='1'/>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Fill' Value='#FF26262A'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='bg' Property='Fill' Value='#FF151517'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='GlassBox' TargetType='TextBox'>
    <Setter Property='Foreground' Value='#FFF4F4F5'/>
    <Setter Property='CaretBrush' Value='White'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource AccentFill}'/>
    <Setter Property='Background' Value='#FF121214'/>
    <Setter Property='BorderBrush' Value='#FF26262A'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Padding' Value='9,7'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='b' CornerRadius='10' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>
            <Grid>
              <Border Padding='{TemplateBinding Padding}' IsHitTestVisible='False'>
                <TextBlock x:Name='ph' Text='{TemplateBinding Tag}' Foreground='#FF63636B' Margin='2,0,0,0' Visibility='Collapsed' TextTrimming='CharacterEllipsis'/>
              </Border>
              <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='Text' Value=''><Setter TargetName='ph' Property='Visibility' Value='Visible'/></Trigger>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource AccentFill}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='GlassArea' TargetType='TextBox' BasedOn='{StaticResource GlassBox}'>
    <Setter Property='AcceptsReturn' Value='True'/>
    <Setter Property='TextWrapping' Value='Wrap'/>
    <Setter Property='VerticalScrollBarVisibility' Value='Auto'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='b' CornerRadius='10' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Stretch'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource AccentFill}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Round' TargetType='CheckBox'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Width='22' Height='22' Background='Transparent'>
            <Ellipse x:Name='o' Stroke='#FF52525B' StrokeThickness='1.6' Fill='Transparent'/>
            <Ellipse x:Name='f' Visibility='Collapsed' Fill='{DynamicResource AccentFill}'/>
            <Path x:Name='m' Data='M6.5,11.5 L9.7,14.6 L15.8,8' Stroke='White' StrokeThickness='2' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Collapsed'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='f' Property='Visibility' Value='Visible'/>
              <Setter TargetName='m' Property='Visibility' Value='Visible'/>
              <Setter TargetName='o' Property='Visibility' Value='Collapsed'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='o' Property='Stroke' Value='#FFA1A1AA'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Grip' TargetType='Thumb'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Grid Background='Transparent'>
            <Path x:Name='p' Data='M14,4 L4,14 M14,9 L9,14' Stroke='#FF3F3F46' StrokeThickness='1.4' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='p' Property='Stroke' Value='#FFA1A1AA'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Seg' TargetType='RadioButton'>
    <Setter Property='Foreground' Value='#FF8E8E96'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <Border x:Name='b' CornerRadius='9' Background='Transparent' Padding='8,6'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='#FFD4D4D8'/></Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='b' Property='Background' Value='#FF26262A'/>
              <Setter Property='Foreground' Value='White'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
    }
}
