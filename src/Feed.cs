// Connected-app notifications, read from Windows' own notification feed (UserNotificationListener).
// - Read-only: we never sign in to Instagram, Pinterest, etc., and never see a password.
// - Only apps already installed and signed in on this PC can appear here (Windows only shows their alerts).
// - Off by default; each app is opt-in. Windows also asks the user for "notification access" permission,
//   which can be revoked any time in Settings > Privacy & security > Notifications.
// - Notification text is shown on the island and then forgotten; only the on/off choices are saved (encrypted).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace GlassReminders
{
    public class SourceSettings
    {
        public bool FeedOn { get; set; }
        public List<string> Enabled { get; set; }   // app names / service keys the user turned on
        public List<string> Seen { get; set; }      // app names noticed in the feed (names only, no content)
        public Dictionary<string, string> Aumids { get; set; }   // app name -> Windows app id (to find its icon / pop-up setting)
        public List<string> Quiet { get; set; }     // apps the user set to "island only"
        public bool QuietAll { get; set; }          // "island only" for every app that's on
        public List<string> BannersOff { get; set; }   // Windows app ids whose pop-up switch we turned off (so we can restore exactly those)
        public SourceSettings() { Enabled = new List<string>(); Seen = new List<string>(); Aumids = new Dictionary<string, string>(); Quiet = new List<string>(); BannersOff = new List<string>(); }
    }

    public class Service
    {
        public string Key, Label, Glyph, Hint; public string[] Match; public System.Windows.Media.Color Color;
        public Service(string key, string label, string glyph, uint rgb, string hint, params string[] match)
        {
            Key = key; Label = label; Glyph = glyph; Hint = hint; Match = match;
            Color = System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        public bool Is(string app) { return Match.Any(m => (app ?? "").IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0); }
    }

    public class FeedItem { public string App, Title, Body; public Service Service; }

    public class Feed
    {
        public static readonly Service[] Services =
        {
            new Service("gmail", "Gmail", "", 0xEA4335, "Install Gmail as an app in Chrome/Edge (⋮ > Cast, save and share > Install page as app), or use Outlook/Mail with your Gmail account.", "Gmail"),
            new Service("messages", "Google Messages", "", 0x1A73E8, "Open messages.google.com in Chrome/Edge and install it as an app, then allow its notifications.", "Messages"),
            new Service("instagram", "Instagram", "", 0xE1306C, "Install the Instagram app from the Microsoft Store (or install instagram.com as an app).", "Instagram"),
            new Service("pinterest", "Pinterest", "", 0xE60023, "Install the Pinterest app from the Microsoft Store (or install pinterest.com as an app).", "Pinterest"),
            new Service("youtube", "YouTube", "", 0xFF0000, "Install youtube.com as an app in Chrome/Edge and allow its notifications.", "YouTube"),
            new Service("whatsapp", "WhatsApp", "", 0x25D366, "Install WhatsApp from the Microsoft Store.", "WhatsApp"),
            new Service("outlook", "Outlook / Mail", "", 0x0A64D2, "Use the Outlook app with notifications on.", "Outlook", "Mail"),
            new Service("discord", "Discord", "", 0x5865F2, "Install the Discord app.", "Discord"),
            new Service("telegram", "Telegram", "", 0x2AABEE, "Install Telegram Desktop.", "Telegram"),
            new Service("slack", "Slack", "", 0x611F69, "Install the Slack app.", "Slack"),
        };

        public SourceSettings Settings;
        public string Status = "Off";
        public event Action<FeedItem> Arrived;
        public event Action SeenChanged;
        readonly Dispatcher ui;
        readonly HashSet<uint> seenIds = new HashSet<uint>();
        readonly HashSet<string> logoTried = new HashSet<string>();
        DispatcherTimer timer;
        bool seeded, polling;

        public Feed(Dispatcher ui)
        {
            this.ui = ui;
            Settings = Secure.Load<SourceSettings>("sources");
            if (Settings.Enabled == null) Settings.Enabled = new List<string>();
            if (Settings.Seen == null) Settings.Seen = new List<string>();
            if (Settings.Aumids == null) Settings.Aumids = new Dictionary<string, string>();
            if (Settings.Quiet == null) Settings.Quiet = new List<string>();
            if (Settings.BannersOff == null) Settings.BannersOff = new List<string>();
            LoadInstalled();
        }

        public void Save() { Secure.Save("sources", Settings); }

        public static Service ServiceFor(string app) { return Services.FirstOrDefault(s => s.Is(app)); }

        public bool IsEnabled(string app)
        {
            var s = ServiceFor(app);
            return Settings.Enabled.Contains(s != null ? s.Key : app);
        }

        // ---- "Island only": the app is shown on the island and Windows' own pop-up is closed.
        // Two layers: (1) Windows' per-app "Show notification banners" switch (same as Windows Settings >
        // System > Notifications > app), which Windows fully applies after the next sign-in, and (2) until then
        // we close the pop-up ourselves right after the island picks it up.
        // Settings.Quiet holds service keys / app names the user chose; it applies as soon as that app is found.

        static Dictionary<string, string> installed;   // apps in Windows' app list: name -> app id

        // Read Windows' own list of installed apps (shell:AppsFolder) once, in the background.
        void LoadInstalled()
        {
            var t = new Thread(() =>
            {
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var type = Type.GetTypeFromProgID("Shell.Application");
                    object shell = Activator.CreateInstance(type);
                    object folder = type.InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { "shell:AppsFolder" });
                    object items = folder.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, folder, null);
                    int count = (int)items.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, items, null);
                    for (int i = 0; i < count; i++)
                    {
                        object it = items.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, items, new object[] { i });
                        var name = (string)it.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, it, null);
                        var path = (string)it.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, it, null);
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(path) && !map.ContainsKey(name)) map[name] = path;
                    }
                }
                catch { }
                ui.BeginInvoke(new Action(() => { installed = map; ApplyBanners(); if (SeenChanged != null) SeenChanged(); }));
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public bool IsInstalled(string key) { return AppsFor(key).Any(a => AumidFor(a) != null); }

        public IEnumerable<string> AppsFor(string key)
        {
            var svc = Services.FirstOrDefault(x => x.Key == key);
            if (svc == null) return new[] { key };
            var names = Settings.Seen.Where(a => svc.Is(a)).ToList();
            if (installed != null) names.AddRange(installed.Keys.Where(n => svc.Is(n) && !names.Contains(n)));
            return names;
        }

        string AumidFor(string app)
        {
            string id;
            if (Settings.Aumids.TryGetValue(app, out id) && !string.IsNullOrEmpty(id)) return id;
            if (installed != null && installed.TryGetValue(app, out id) && id.Contains("!")) return id;   // Store apps ("Package!App")
            return null;
        }

        // Safety alerts always keep their normal Windows pop-up.
        static readonly string[] NeverQuiet = { "Windows Security", "Microsoft Defender", "Security and Maintenance" };
        public static bool CanQuiet(string key) { return !NeverQuiet.Contains(key); }
        public bool IsQuiet(string key) { return !NeverQuiet.Contains(key) && (Settings.Quiet.Contains(key) || (Settings.QuietAll && Settings.Enabled.Contains(key))); }

        // Used while reading the feed: should this app's Windows pop-up be closed?
        public bool QuietApp(string app)
        {
            var svc = ServiceFor(app);
            string key = svc != null ? svc.Key : app;
            return Settings.FeedOn && Settings.Enabled.Contains(key) && IsQuiet(key);
        }

        public void SetQuiet(string key, bool quiet)
        {
            Settings.Quiet.Remove(key);
            if (quiet) Settings.Quiet.Add(key);
            ApplyBanners();
        }

        public void SetQuietAll(bool on) { Settings.QuietAll = on; ApplyBanners(); }

        // Make Windows' banner switches match the user's choices, and give back any we no longer need.
        public void ApplyBanners()
        {
            var want = new HashSet<string>();
            if (Settings.FeedOn)
                foreach (var key in Settings.Enabled.ToList())
                    if (IsQuiet(key))
                        foreach (var app in AppsFor(key)) { var id = AumidFor(app); if (id != null) want.Add(id); }
            foreach (var id in want)
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\" + id))
                        k.SetValue("ShowBanner", 0, Microsoft.Win32.RegistryValueKind.DWord);
                    if (!Settings.BannersOff.Contains(id)) Settings.BannersOff.Add(id);
                }
                catch { }
            }
            foreach (var id in Settings.BannersOff.ToList())
            {
                if (want.Contains(id)) continue;
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\" + id, true))
                        if (k != null) k.DeleteValue("ShowBanner", false);
                }
                catch { }
                Settings.BannersOff.Remove(id);
            }
            Retime();
            Save();
        }

        // Give Windows back every pop-up we turned off.
        public void RestoreAllPopups() { ApplyBanners(); }

        public void Start()
        {
            if (!Settings.FeedOn) { Stop(); Status = "Off"; return; }
            UserNotificationListener l;
            try { l = UserNotificationListener.Current; }
            catch (Exception) { Status = "This version of Windows doesn't allow reading notifications."; return; }
            UserNotificationListenerAccessStatus st;
            try { st = l.GetAccessStatus(); } catch { st = UserNotificationListenerAccessStatus.Unspecified; }
            if (st == UserNotificationListenerAccessStatus.Allowed) { Begin(); return; }
            if (st == UserNotificationListenerAccessStatus.Denied)
            {
                Status = "Windows is blocking notification access. Turn it on in Settings > Privacy & security > Notifications.";
                return;
            }
            Status = "Asking Windows for permission…";
            try
            {
                var op = l.RequestAccessAsync();   // Windows shows its own consent prompt
                op.Completed = (o, s) => ui.BeginInvoke(new Action(() =>
                {
                    var r = s == AsyncStatus.Completed ? o.GetResults() : UserNotificationListenerAccessStatus.Denied;
                    if (r == UserNotificationListenerAccessStatus.Allowed) Begin();
                    else Status = "Permission not given. You can allow it in Settings > Privacy & security > Notifications.";
                    if (SeenChanged != null) SeenChanged();
                }));
            }
            catch { Status = "Couldn't ask Windows for permission."; }
        }

        public void Stop()
        {
            if (timer != null) timer.Stop();
            seeded = false; seenIds.Clear();
        }

        void Begin()
        {
            Status = "On — reading Windows notifications on this PC";
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(4) };
                timer.Tick += delegate { Poll(); };
            }
            timer.Interval = TimeSpan.FromSeconds(AnyQuiet ? 1 : 4);   // check often when we're hiding pop-ups
            timer.Start();
            Poll();
        }

        bool AnyQuiet { get { return Settings.QuietAll || Settings.Quiet.Count > 0; } }
        public void Retime() { if (timer != null) timer.Interval = TimeSpan.FromSeconds(AnyQuiet ? 1 : 4); }

        void Poll()
        {
            if (polling || !Settings.FeedOn) return;
            polling = true;
            var quiet = new HashSet<string>(Settings.Quiet);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var fresh = new List<FeedItem>();
                var apps = new List<string>();
                var aumids = new Dictionary<string, string>();
                try
                {
                    var op = UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast);
                    var until = DateTime.Now.AddSeconds(5);
                    while (op.Status == AsyncStatus.Started && DateTime.Now < until) Thread.Sleep(25);
                    if (op.Status == AsyncStatus.Completed)
                    {
                        var list = op.GetResults();
                        var ids = new HashSet<uint>();
                        foreach (var n in list)
                        {
                            ids.Add(n.Id);
                            string app = "App";
                            try { app = n.AppInfo.DisplayInfo.DisplayName; } catch { }
                            apps.Add(app);
                            try { if (!aumids.ContainsKey(app)) aumids[app] = n.AppInfo.AppUserModelId; } catch { }
                            if (!logoTried.Contains(app)) { logoTried.Add(app); AppIcons.Fetch(app, n.AppInfo); }
                            if (seenIds.Contains(n.Id)) continue;
                            seenIds.Add(n.Id);
                            if (!seeded) continue;   // don't replay what was already in Action Center
                            string title = "", body = "";
                            try
                            {
                                var b = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                                if (b != null)
                                {
                                    var t = b.GetTextElements().Select(e => e.Text).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                                    if (t.Count > 0) title = t[0];
                                    if (t.Count > 1) body = string.Join(" · ", t.Skip(1));
                                }
                            }
                            catch { }
                            fresh.Add(new FeedItem { App = app, Title = title, Body = body, Service = ServiceFor(app) });
                            // "Island only": close Windows' own pop-up for this app now that the island has it
                            if (QuietApp(app)) try { UserNotificationListener.Current.RemoveNotification(n.Id); } catch { }
                        }
                        seenIds.IntersectWith(ids);
                        seeded = true;
                    }
                }
                catch { }
                ui.BeginInvoke(new Action(() =>
                {
                    polling = false;
                    bool newApp = false;
                    foreach (var a in apps.Distinct())
                        if (!Settings.Seen.Contains(a) && a != "Glass Reminders") { Settings.Seen.Add(a); newApp = true; }
                    foreach (var kv in aumids)
                        if (!string.IsNullOrEmpty(kv.Value) && (!Settings.Aumids.ContainsKey(kv.Key) || Settings.Aumids[kv.Key] != kv.Value)) { Settings.Aumids[kv.Key] = kv.Value; newApp = true; }
                    if (newApp) { ApplyBanners(); if (SeenChanged != null) SeenChanged(); }
                    foreach (var f in fresh)
                        if (Settings.FeedOn && IsEnabled(f.App) && Arrived != null) Arrived(f);
                }));
            });
        }
    }
}
