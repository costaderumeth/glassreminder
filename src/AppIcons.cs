// Real app logos for the island and the settings list.
// - Store apps (Instagram, WhatsApp, Pinterest, Claudeâ€¦): Windows hands us the app's own logo.
// - Desktop apps and sites installed as apps (Chrome, Gmail/YouTube web appsâ€¦): we use the icon of
//   the app's Start-menu shortcut.
// Logos are cached as small PNGs in %LOCALAPPDATA%\GlassReminders\icons. Nothing is downloaded.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace GlassReminders
{
    public static class AppIcons
    {
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, string> shortcuts;   // shortcut name -> .lnk path
        static readonly object gate = new object();

        static string Dir { get { var d = Path.Combine(Secure.Dir, "icons-v3"); Directory.CreateDirectory(d); return d; } }

        static string FileFor(string app)
        {
            var safe = new string((app ?? "app").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
            return Path.Combine(Dir, safe + ".png");
        }

        // Worker thread: save this app's logo if we don't have one yet.
        public static void Fetch(string app, Windows.ApplicationModel.AppInfo info)
        {
            var file = FileFor(app);
            if (File.Exists(file)) return;
            try
            {
                var op = info.DisplayInfo.GetLogo(new Size(256, 256)).OpenReadAsync();
                if (Wait(op))
                {
                    var s = op.GetResults();
                    uint len = (uint)s.Size;
                    var r = new DataReader(s.GetInputStreamAt(0));
                    var load = r.LoadAsync(len);
                    if (Wait(load) && len > 0)
                    {
                        var b = new byte[len];
                        r.ReadBytes(b);
                        File.WriteAllBytes(file, b);
                        Trim(file);
                        return;
                    }
                }
            }
            catch { /* desktop apps have no packaged logo */ }
            FromShortcut(app, file);
        }

        // Cut away empty transparent margins so every logo fills its tile the same way.
        static void Trim(string file)
        {
            try
            {
                System.Drawing.Bitmap src;
                using (var fs = File.OpenRead(file)) src = new System.Drawing.Bitmap(fs);
                using (src)
                {
                    int w = src.Width, h = src.Height, l = w, t = h, r = -1, b = -1;
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                            if (src.GetPixel(x, y).A > 24) { if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; if (y > b) b = y; }
                    if (r < 0) return;
                    int cw = r - l + 1, ch = b - t + 1, side = Math.Max(cw, ch);
                    if (side >= Math.Max(w, h) * 0.9) return;   // already fills its canvas
                    int pad = Math.Max(1, side / 24);
                    using (var dst = new System.Drawing.Bitmap(side + pad * 2, side + pad * 2))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(dst))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, new System.Drawing.Rectangle(pad + (side - cw) / 2, pad + (side - ch) / 2, cw, ch), new System.Drawing.Rectangle(l, t, cw, ch), System.Drawing.GraphicsUnit.Pixel);
                        }
                        src.Dispose();
                        dst.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }
            catch { }
        }

        static bool Wait(IAsyncInfo op)
        {
            var until = DateTime.Now.AddSeconds(4);
            while (op.Status == AsyncStatus.Started && DateTime.Now < until) Thread.Sleep(15);
            return op.Status == AsyncStatus.Completed;
        }

        static bool FromShortcut(string name, string file)
        {
            try
            {
                lock (gate)
                {
                    if (shortcuts == null)
                    {
                        shortcuts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) })
                            try
                            {
                                foreach (var f in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                                {
                                    var n = Path.GetFileNameWithoutExtension(f);
                                    if (!shortcuts.ContainsKey(n)) shortcuts[n] = f;
                                }
                            }
                            catch { }
                    }
                }
                string lnk;
                if (!shortcuts.TryGetValue(name, out lnk))
                {
                    // e.g. "Blender" -> "Blender 5.2"
                    var key = shortcuts.Keys.Where(k => k.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase)).OrderByDescending(k => k).FirstOrDefault();
                    if (key == null) return false;
                    lnk = shortcuts[key];
                }
                var ico = IconOfTarget(lnk) ?? System.Drawing.Icon.ExtractAssociatedIcon(lnk);
                using (ico)
                using (var bmp = ico.ToBitmap())
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                Trim(file);
                return true;
            }
            catch { return false; }
        }

        // The icon the shortcut points at (no shortcut-arrow overlay), largest size Windows has.
        static System.Drawing.Icon IconOfTarget(string lnk)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                string loc = (string)sc.GetType().InvokeMember("IconLocation", System.Reflection.BindingFlags.GetProperty, null, sc, null) ?? "";
                string target = (string)sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) ?? "";
                string path = target; int index = 0;
                int comma = loc.LastIndexOf(',');
                string lp = comma > 0 ? loc.Substring(0, comma) : loc;
                if (lp.Length > 0 && File.Exists(Environment.ExpandEnvironmentVariables(lp)))
                {
                    path = Environment.ExpandEnvironmentVariables(lp);
                    if (comma > 0) int.TryParse(loc.Substring(comma + 1), out index);
                }
                if (!File.Exists(path)) return null;
                IntPtr big;
                if (PrivateExtractIcons(path, index, 256, 256, out big, IntPtr.Zero, 1, 0) > 0 && big != IntPtr.Zero)
                {
                    var ico = (System.Drawing.Icon)System.Drawing.Icon.FromHandle(big).Clone();
                    DestroyIcon(big);
                    return ico;
                }
                return System.Drawing.Icon.ExtractAssociatedIcon(path);
            }
            catch { return null; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, out IntPtr icon, IntPtr id, uint count, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        // UI thread: the logo for an app (or for any of a service's app names), or null.
        public static ImageSource Get(params string[] names)
        {
            foreach (var name in names.Where(n => !string.IsNullOrEmpty(n)))
            {
                ImageSource img;
                if (cache.TryGetValue(name, out img) && img != null) return img;
                var file = FileFor(name);
                if (!File.Exists(file)) FromShortcut(name, file);   // e.g. Gmail installed as a Chrome app
                if (File.Exists(file))
                {
                    try
                    {
                        var b = new BitmapImage();
                        b.BeginInit();
                        b.CacheOption = BitmapCacheOption.OnLoad;
                        b.UriSource = new Uri(file);
                        b.EndInit();
                        b.Freeze();
                        cache[name] = b;
                        return b;
                    }
                    catch { }
                }
            }
            return null;
        }
    }
}
