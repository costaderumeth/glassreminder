// Things the island tracks on its own, all read locally on this PC:
// - Downloads: browsers save unfinished downloads as *.crdownload (Chrome/Edge) or *.part (Firefox)
//   in the Downloads folder. We watch those files grow and show a live activity until they finish.
//   Browsers don't write the total size into the file, so the bar shows activity + size + speed, not a %.
// - Claude usage: Claude Code writes a log of every reply (with token counts) to
//   %USERPROFILE%\.claude\projects. We add up the tokens. Anthropic doesn't store your plan's limit
//   on this PC, so "remaining" is only an estimate against a budget you set.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Threading;

namespace GlassReminders
{
    public class DownloadWatcher
    {
        static readonly string[] Partial = { ".crdownload", ".part", ".partial", ".download", ".opdownload" };
        readonly Island island;
        readonly DispatcherTimer timer;
        readonly Dictionary<string, Tuple<long, DateTime, double>> seen = new Dictionary<string, Tuple<long, DateTime, double>>();   // path -> last size, time, speed
        public readonly string Folder;
        public bool Enabled { get { return timer.IsEnabled; } set { if (value) timer.Start(); else timer.Stop(); } }

        public DownloadWatcher(Island island, Dispatcher ui)
        {
            this.island = island;
            Folder = DownloadsFolder();
            timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += delegate { Tick(); };
        }

        void Tick()
        {
            List<FileInfo> now;
            try { now = new DirectoryInfo(Folder).GetFiles().Where(f => Partial.Contains(f.Extension.ToLowerInvariant())).ToList(); }
            catch { return; }
            var live = new HashSet<string>();
            foreach (var f in now)
            {
                live.Add(f.FullName);
                long size; try { f.Refresh(); size = f.Length; } catch { continue; }
                Tuple<long, DateTime, double> prev;
                double speed = 0;
                bool changed = true;
                if (seen.TryGetValue(f.FullName, out prev))
                {
                    double secs = (DateTime.Now - prev.Item2).TotalSeconds;
                    speed = secs > 0 ? Math.Max(0, (size - prev.Item1) / secs) : prev.Item3;
                    speed = prev.Item3 > 0 ? prev.Item3 * 0.6 + speed * 0.4 : speed;   // smooth it
                    changed = size != prev.Item1;
                }
                else if ((DateTime.Now - f.LastWriteTime).TotalMinutes > 2) { seen[f.FullName] = Tuple.Create(size, DateTime.Now, 0.0); continue; }   // old leftover, ignore
                seen[f.FullName] = Tuple.Create(size, DateTime.Now, speed);
                if (!changed && island.HasActivity(Id(f.FullName))) continue;
                island.SetActivity(new IslandActivity
                {
                    Id = Id(f.FullName),
                    Title = "Downloading " + NiceName(f.FullName),
                    Detail = Size(size) + (speed > 1024 ? " · " + Size((long)speed) + "/s" : ""),
                    Glyph = "",
                    Progress = -1,
                    Accent = System.Windows.Media.Color.FromRgb(90, 140, 255)
                });
            }
            foreach (var gone in seen.Keys.Where(k => !live.Contains(k)).ToList())
            {
                var final = gone.Substring(0, gone.Length - Path.GetExtension(gone).Length);
                seen.Remove(gone);
                if (!island.HasActivity(Id(gone))) continue;
                if (File.Exists(final))
                {
                    long len = 0; try { len = new FileInfo(final).Length; } catch { }
                    island.EndActivity(Id(gone), "Downloaded " + Path.GetFileName(final), Size(len) + " · in Downloads", false);
                }
                else
                {
                    // Chrome renames "Unconfirmed 123.crdownload" to the real name: find the newest finished file
                    var newest = SafeNewest();
                    if (newest != null && (DateTime.Now - newest.LastWriteTime).TotalSeconds < 10)
                        island.EndActivity(Id(gone), "Downloaded " + newest.Name, Size(newest.Length) + " · in Downloads", false);
                    else island.EndActivity(Id(gone), null, null, false);   // cancelled
                }
            }
        }

        FileInfo SafeNewest()
        {
            try { return new DirectoryInfo(Folder).GetFiles().Where(f => !Partial.Contains(f.Extension.ToLowerInvariant())).OrderByDescending(f => f.LastWriteTime).FirstOrDefault(); }
            catch { return null; }
        }

        static string Id(string path) { return "dl:" + path.ToLowerInvariant(); }

        static string NiceName(string path)
        {
            var n = Path.GetFileNameWithoutExtension(path);
            return n.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase) ? "a file" : n;
        }

        public static string Size(long b)
        {
            if (b >= 1L << 30) return (b / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            if (b >= 1L << 20) return (b / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            if (b >= 1024) return (b / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
            return b + " B";
        }

        static string DownloadsFolder()
        {
            IntPtr p;
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
            {
                var s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                return s;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    }

    // ------------------------------------------------------------------ Claude Code usage (local logs)
    public class ClaudeUsage
    {
        public long Last5h, Today;
        public DateTime WindowStart;   // oldest reply inside the current 5-hour window
        public int Replies5h;

        readonly Dictionary<string, long> offsets = new Dictionary<string, long>();
        readonly HashSet<string> ids = new HashSet<string>();
        readonly List<Tuple<DateTime, long>> entries = new List<Tuple<DateTime, long>>();
        static readonly Regex RxId = new Regex("\"id\":\"(msg_[^\"]+)\"");
        static readonly Regex RxTime = new Regex("\"timestamp\":\"([^\"]+)\"");
        static readonly Regex RxUsage = new Regex("\"usage\":\\{([^}]*)\\}");
        static readonly Regex RxNum = new Regex("\"(input_tokens|output_tokens|cache_creation_input_tokens)\":(\\d+)");
        readonly object gate = new object();

        public static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"); } }

        // Reads only new lines since last time, so it's cheap to call every minute.
        public void Refresh()
        {
            lock (gate)
            {
                var cutoff = DateTime.Now.AddHours(-30);
                try
                {
                    if (!Directory.Exists(Root)) return;
                    foreach (var f in Directory.EnumerateFiles(Root, "*.jsonl", SearchOption.AllDirectories))
                    {
                        DateTime mod;
                        try { mod = File.GetLastWriteTime(f); } catch { continue; }
                        if (mod < cutoff) continue;
                        long off; offsets.TryGetValue(f, out off);
                        try
                        {
                            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            {
                                if (fs.Length < off) off = 0;
                                fs.Seek(off, SeekOrigin.Begin);
                                var buf = new byte[fs.Length - off];
                                int got = 0, n;
                                while (got < buf.Length && (n = fs.Read(buf, got, buf.Length - got)) > 0) got += n;
                                int lastNl = Array.LastIndexOf(buf, (byte)'\n', Math.Max(0, got - 1));
                                if (got == 0 || lastNl < 0) continue;              // no complete new line yet
                                offsets[f] = off + lastNl + 1;                      // next time, start after the last complete line
                                foreach (var line in Encoding.UTF8.GetString(buf, 0, lastNl + 1).Split('\n'))
                                {
                                    if (line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) continue;
                                    var id = RxId.Match(line); var tm = RxTime.Match(line); var us = RxUsage.Match(line);
                                    if (!id.Success || !tm.Success || !us.Success) continue;
                                    if (!ids.Add(id.Groups[1].Value)) continue;
                                    DateTime t;
                                    if (!DateTime.TryParse(tm.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out t)) continue;
                                    long sum = 0;
                                    foreach (Match m in RxNum.Matches(us.Groups[1].Value)) sum += long.Parse(m.Groups[2].Value);
                                    entries.Add(Tuple.Create(t.ToLocalTime(), sum));
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                entries.RemoveAll(e => e.Item1 < cutoff);
                var from5 = DateTime.Now.AddHours(-5);
                var in5 = entries.Where(e => e.Item1 >= from5).ToList();
                Last5h = in5.Sum(e => e.Item2);
                Replies5h = in5.Count;
                WindowStart = in5.Count > 0 ? in5.Min(e => e.Item1) : DateTime.MinValue;
                Today = entries.Where(e => e.Item1.Date == DateTime.Today).Sum(e => e.Item2);
            }
        }

        public static string Tokens(long n)
        {
            if (n >= 1000000) return (n / 1000000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M";
            if (n >= 1000) return (n / 1000.0).ToString("0", CultureInfo.InvariantCulture) + "K";
            return n.ToString(CultureInfo.InvariantCulture);
        }

        // One line for the island, e.g. "820K tokens in 5 h · ~45% of your budget left · resets ~3:10 PM"
        public string Summary(long budget)
        {
            if (Replies5h == 0) return "No Claude Code use in the last 5 hours";
            var s = Tokens(Last5h) + " tokens in last 5 h";
            if (budget > 0)
            {
                double left = Math.Max(0, 1 - Last5h / (double)budget);
                s += " · ~" + Math.Round(left * 100) + "% of budget left";
            }
            if (WindowStart != DateTime.MinValue) s += " · frees up ~" + WindowStart.AddHours(5).ToString("h:mm tt");
            return s;
        }
    }
}
