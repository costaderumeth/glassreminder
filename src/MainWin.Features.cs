// Island, task-done hook, clipboard tab and the settings/privacy page.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace GlassReminders
{
    public partial class MainWin
    {
        Island island;
        readonly ClipWatcher clip = new ClipWatcher();
        Feed feed;
        GmailConnector gmail;
        RadioButton segClip, kEmail, kLetter, kNote;
        Button gearBtn, footerBtn2;
        ScrollViewer scroll;
        Grid clipForm;
        TextBox cTo, cName, cOut;
        string prevTab, clipSource;
        double heightBeforeEditor;

        void RestoreEditorHeight()
        {
            if (heightBeforeEditor > 0) { Height = heightBeforeEditor; heightBeforeEditor = 0; }
        }
        System.Windows.Threading.DispatcherTimer noteTimer;

        void InitFeatures(string[] startArgs)
        {
            island = new Island { Resting = data.Settings.ShowPill };
            ApplyIslandTheme();
            island.SetPlacement(data.Settings.IslandPos ?? "bottom", data.Settings.IslandPos == null ? 12 : data.Settings.IslandGap);
            downloads = new DownloadWatcher(island, Dispatcher);
            Loaded += delegate { downloads.Enabled = !data.Settings.NoDownloads; };
            var usageTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            usageTimer.Tick += delegate { RefreshUsage(null); };
            Loaded += delegate { RefreshUsage(null); usageTimer.Start(); };
            island.RestClicked += delegate { Activate(); };
            island.HideRequested += delegate { SetIslandResting(false); };
            Loaded += delegate
            {
                island.Show();
                if (startArgs != null && startArgs.Length > 0) HandleArgs(startArgs);
                else SayHi();   // the app starts with Windows, so this is "hello" after sign-in
            };
            // say hi when the PC is unlocked or wakes from sleep
            Microsoft.Win32.SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) Dispatcher.BeginInvoke(new Action(SayHi)); };
            Microsoft.Win32.SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == Microsoft.Win32.PowerModes.Resume) Dispatcher.BeginInvoke(new Action(SayHi)); };
            Closing += delegate { island.Close(); };

            clip.Paused = data.Settings.ClipPaused;
            clip.Changed += delegate { if (tab == "clip" && clipForm.Visibility != Visibility.Visible) Render(); };

            feed = new Feed(Dispatcher);
            feed.Arrived += f => island.Show(new IslandMsg
            {
                Title = string.IsNullOrEmpty(f.Title) ? f.App : f.Title,
                Body = f.Body,
                Source = f.Service != null ? f.Service.Label : f.App,
                Glyph = f.Service != null ? f.Service.Glyph : "",
                Accent = f.Service != null ? f.Service.Color : Color.FromRgb(140, 170, 255),
                Logo = AppIcons.Get(f.App),
                Wiggle = TaskWord(f.Title + " " + f.Body) != 0,
                Seconds = 6
            });
            feed.SeenChanged += delegate { if (tab == "settings") Render(); };
            Loaded += delegate { feed.Start(); };

            gmail = new GmailConnector(Dispatcher);
            gmail.Arrived += f => island.Show(new IslandMsg { Title = f.Title, Body = f.Body, Source = "Gmail", Glyph = "", Accent = f.Service.Color, Logo = AppIcons.Get(feed.AppsFor("gmail").Concat(new[] { "Gmail" }).ToArray()) });
            gmail.StatusChanged += delegate { if (tab == "settings") Render(); };

            Ipc.Listen(args => Dispatcher.BeginInvoke(new Action(() => HandleArgs(args))));
        }

        // --done "label" | --notify "title" "body" | --watch <pid|name> ["label"] | --show
        void HandleArgs(string[] a)
        {
            if (a == null || a.Length == 0) return;
            string cmd = a[0].ToLowerInvariant().TrimStart('-', '/');
            string a1 = a.Length > 1 ? a[1] : null, a2 = a.Length > 2 ? a[2] : null;
            if (cmd == "done")
            {
                string label = Trim(a1, 80);
                if (label != null && label.StartsWith("Claude", StringComparison.OrdinalIgnoreCase))
                {
                    // Claude Code finished: wiggle + how many tokens were used recently (from local logs)
                    RefreshUsage(() => island.EndActivity("claude", label, "Finished " + DateTime.Now.ToString("h:mm tt") + " · " + usage.Summary(data.Settings.ClaudeBudget), false));
                }
                else island.Done(label);
            }
            else if (cmd == "progress" && a1 != null)
            {
                // --progress <id> <percent or -1> "Title" ["detail"]
                double pct;
                if (!double.TryParse(a2 ?? "-1", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pct)) pct = -1;
                string id = a1.ToLowerInvariant();
                island.SetActivity(new IslandActivity
                {
                    Id = id, Title = Trim(a.Length > 3 ? a[3] : null, 70) ?? "Working…", Detail = Trim(a.Length > 4 ? a[4] : null, 90),
                    Progress = pct < 0 ? -1 : Math.Min(1, pct / 100.0),
                    Logo = AppIcons.Get(id == "blender" ? "Blender" : id == "claude" ? "Claude" : id),
                    Glyph = id == "blender" ? "\uE7F4" : "\uE916",
                    StaleMinutes = id == "claude" ? 90 : 3   // Claude can think for a long time
                });
            }
            else if (cmd == "finish" && a1 != null)
            {
                // --finish <id> ["Title"] ["detail"] [--failed]
                bool failed = a.Any(x => x.Equals("--failed", StringComparison.OrdinalIgnoreCase));
                var rest = a.Skip(2).Where(x => !x.StartsWith("--")).ToArray();
                island.EndActivity(a1.ToLowerInvariant(), Trim(rest.Length > 0 ? rest[0] : null, 80) ?? (failed ? "Task failed" : "Task finished"), Trim(rest.Length > 1 ? rest[1] : null, 90), failed);
            }
            else if (cmd == "notify") island.Show(new IslandMsg { Title = Trim(a1, 80) ?? "Glass Reminders", Body = Trim(a2, 200), Source = "Message", Glyph = "" });
            else if (cmd == "watch" && a1 != null)
            {
                string wid = "watch:" + a1.ToLowerInvariant();
                var name = Ipc.Watch(a1, Trim(a2, 80), lbl => Dispatcher.BeginInvoke(new Action(() => island.EndActivity(wid, lbl, "Finished " + DateTime.Now.ToString("h:mm tt"), false))));
                if (name == null)
                    island.Show(new IslandMsg { Title = "Couldn't find \"" + Trim(a1, 40) + "\"", Body = "Use a process id or name, e.g. --watch node", Source = "Watch", Glyph = "\uE783", Accent = Color.FromRgb(255, 107, 107), Seconds = 4 });
                else
                    island.SetActivity(new IslandActivity { Id = wid, Title = Trim(a2, 70) ?? ("Waiting for " + name), Detail = "The island lets you know when " + name + " finishes", Glyph = "\uE916", Logo = AppIcons.Get(name) });
            }
            else if (cmd == "show") Activate();
            else if (cmd == "settings" || cmd == "clipboard") { SelectTab(cmd == "settings" ? "settings" : "clip"); Activate(); }
        }

        static string Trim(string s, int n) { if (s == null) return null; s = s.Trim(); return s.Length > n ? s.Substring(0, n) + "…" : s; }

        DownloadWatcher downloads;
        readonly ClaudeUsage usage = new ClaudeUsage();

        // 1 = "finished/done/ready…", -1 = "failed/error", 0 = neither
        static int TaskWord(string text)
        {
            var t = " " + (text ?? "").ToLowerInvariant() + " ";
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(failed|failure|error|crashed)\b")) return -1;
            if (System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(completed?|finished|done|ready|succeeded|success|exported|rendered)\b")) return 1;
            return 0;
        }

        void RefreshUsage(Action then)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { usage.Refresh(); } catch { }
                Dispatcher.BeginInvoke(new Action(() => { if (then != null) then(); if (tab == "settings" && formHost.Visibility != Visibility.Visible) { } }));
            });
        }

        void ShowUsage()
        {
            RefreshUsage(() => island.Show(new IslandMsg
            {
                Title = "Claude Code · " + ClaudeUsage.Tokens(usage.Last5h) + " tokens in 5 h",
                Body = usage.Summary(data.Settings.ClaudeBudget).Replace(ClaudeUsage.Tokens(usage.Last5h) + " tokens in last 5 h · ", "") + " · today " + ClaudeUsage.Tokens(usage.Today),
                Source = "Usage", Glyph = "\uE9D9", Logo = AppIcons.Get("Claude"), Seconds = 7
            }));
        }

        Color accentA = Color.FromRgb(139, 92, 246), accentB = Color.FromRgb(236, 72, 153);

        void ApplyIslandTheme()
        {
            var name = data.Settings.IslandTheme ?? "Nebula";
            var p = IslandTheme.Presets.FirstOrDefault(x => x.Name == name);
            if (p == null && name != "Custom") { p = IslandTheme.Presets[0]; data.Settings.IslandTheme = p.Name; }   // older gradient styles -> Violet
            Color a = p != null ? p.A : Hex(data.Settings.ThemeA, Color.FromRgb(139, 92, 246));
            Color b = p != null ? p.B : Hex(data.Settings.ThemeB, Color.FromRgb(236, 72, 153));
            island.ApplyTheme(a, b);
            // the same two colours tint the app's switches and main buttons
            Application.Current.Resources["AccentFill"] = new SolidColorBrush(a);
            accentA = a; accentB = b;
        }

        static Color Hex(string h, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(h); } catch { return fallback; }
        }

        static readonly string[] Swatches = { "#8B5CF6", "#A855F7", "#EC4899", "#F43F5E", "#F97316", "#EAB308", "#22C55E", "#14B8A6", "#06B6D4", "#3B82F6", "#6366F1", "#9CA3AF" };

        // ---- Blender: install a tiny startup script that reports render progress to this app
        static string[] BlenderStartupDirs()
        {
            var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blender Foundation", "Blender");
            try
            {
                return System.IO.Directory.GetDirectories(root).Where(d => { double v; return double.TryParse(System.IO.Path.GetFileName(d), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 2.8; })
                    .Select(d => System.IO.Path.Combine(d, "scripts", "startup")).ToArray();
            }
            catch { return new string[0]; }
        }

        static bool BlenderInstalled() { return BlenderStartupDirs().Any(d => System.IO.File.Exists(System.IO.Path.Combine(d, "glass_reminders_blender.py"))); }

        string InstallBlender(bool install)
        {
            var dirs = BlenderStartupDirs();
            if (dirs.Length == 0) return "Blender's settings folder wasn't found. Open Blender once, then try again.";
            string template = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "integrations", "glass_reminders_blender.py");
            if (install && !System.IO.File.Exists(template)) return "The Blender script is missing from the app's integrations folder.";
            int n = 0;
            foreach (var d in dirs)
            {
                var target = System.IO.Path.Combine(d, "glass_reminders_blender.py");
                try
                {
                    if (install)
                    {
                        System.IO.Directory.CreateDirectory(d);
                        System.IO.File.WriteAllText(target, System.IO.File.ReadAllText(template).Replace("__GLASS_REMINDERS_EXE__", System.Reflection.Assembly.GetExecutingAssembly().Location));
                    }
                    else if (System.IO.File.Exists(target)) System.IO.File.Delete(target);
                    n++;
                }
                catch { }
            }
            return install ? "Added to " + n + " Blender version" + (n == 1 ? "" : "s") + ". Restart Blender, then render." : "Removed from Blender.";
        }

        DateTime lastHi = DateTime.MinValue;

        // "Hi" when the desktop wakes up: a greeting plus what's due today.
        void SayHi()
        {
            if (data.Settings.NoHi || (DateTime.Now - lastHi).TotalMinutes < 3) return;
            lastHi = DateTime.Now;
            int hour = DateTime.Now.Hour;
            string part = hour < 5 ? "Hi" : hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
            string name = (data.Settings.SenderName ?? "").Trim().Split(' ')[0];
            var bits = new List<string>();
            int due = data.Todos.Count(t => !t.Done && IsDueOrOver(t));
            if (due > 0) bits.Add(due + (due == 1 ? " to-do due" : " to-dos due"));
            foreach (var s in data.Subs.Where(x => (NextDate(x) - DateTime.Today).Days <= 1).Take(2))
                bits.Add(s.Name + ((NextDate(s) - DateTime.Today).Days == 0 ? " renews today" : " renews tomorrow"));
            island.Show(new IslandMsg
            {
                Title = part + (name.Length > 0 ? ", " + name : "") + (hour >= 5 ? "" : " — up late?"),
                Body = bits.Count > 0 ? string.Join(" · ", bits) : "Nothing due today",
                Source = DateTime.Now.ToString("ddd d MMM"),
                Glyph = hour >= 6 && hour < 18 ? "\uE706" : "\uE708",
                Accent = hour >= 6 && hour < 18 ? Color.FromRgb(255, 190, 80) : Color.FromRgb(130, 120, 255),
                Seconds = 5,
                OnClick = () => Activate()
            });
        }

        void SetIslandResting(bool on)
        {
            data.Settings.ShowPill = on;
            island.Resting = on;
            ScheduleSave();
            if (tab == "settings") Render();
        }

        void FooterNote(string text)
        {
            footerText.Text = text;
            if (noteTimer == null)
            {
                noteTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
                noteTimer.Tick += delegate { noteTimer.Stop(); if (formHost.Visibility != Visibility.Visible || tab != "clip") Render(); else footerText.Text = ""; };
            }
            noteTimer.Stop(); noteTimer.Start();
        }

        // ------------------------------------------------------------ clipboard tab
        void RenderClip()
        {
            var items = clip.Store.Items;
            if (items.Count == 0)
                list.Children.Add(Empty("", clip.Paused ? "History is paused" : "Nothing copied yet", clip.Paused ? "Press Resume to save copied text again" : "Copied text appears here, saved only on this PC"));
            foreach (var it in items) list.Children.Add(ClipCard(it));
            footerText.Text = (clip.Paused ? "Paused · " : "") + items.Count + " saved · encrypted on this PC";
            footerBtn2.Visibility = Visibility.Visible;
            footerBtn2.Content = clip.Paused ? "Resume" : "Pause";
            footerBtn.Content = "Clear";
            footerBtn.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        UIElement ClipCard(ClipItem it)
        {
            Grid g; Button del;
            var card = Card(out g, out del);
            card.Cursor = Cursors.Hand;
            card.ToolTip = "Click to copy again";
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string preview = it.Text.Trim();
            if (preview.Length > 220) preview = preview.Substring(0, 220) + "…";
            mid.Children.Add(new TextBlock { Text = preview, FontSize = 12.5, Foreground = TextHi, TextWrapping = TextWrapping.Wrap, MaxHeight = 52, TextTrimming = TextTrimming.CharacterEllipsis });
            DateTime at; string when = "";
            if (DateTime.TryParse(it.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
            {
                var ago = DateTime.Now - at;
                when = ago.TotalMinutes < 1 ? "Just now" : ago.TotalHours < 1 ? (int)ago.TotalMinutes + " min ago" : at.Date == DateTime.Today ? at.ToString("h:mm tt") : at.ToString("d MMM, h:mm tt");
            }
            int words = it.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
            mid.Children.Add(new TextBlock { Text = when + " · " + words + (words == 1 ? " word" : " words"), FontSize = 11, Foreground = TextLo, Margin = new Thickness(0, 3, 0, 0) });
            g.Children.Add(mid);

            var fmt = IconButton("", "Format as email / letter / note", 24);
            ((TextBlock)fmt.Content).FontSize = 10.5;
            fmt.VerticalAlignment = VerticalAlignment.Center; fmt.Margin = new Thickness(6, 0, 0, 0); fmt.Opacity = 0;
            fmt.Click += (s, e) => { OpenClipForm(it.Text); e.Handled = true; };
            card.MouseEnter += delegate { fmt.Opacity = 1; };
            card.MouseLeave += delegate { fmt.Opacity = 0; };
            Grid.SetColumn(fmt, 1);
            g.Children.Add(fmt);

            Grid.SetColumn(del, 2);
            del.Click += (s, e) => { clip.Remove(it); e.Handled = true; };
            g.Children.Add(del);

            card.MouseLeftButtonUp += (s, e) =>
            {
                if (e.OriginalSource is DependencyObject && FindParent<Button>((DependencyObject)e.OriginalSource) != null) return;
                clip.CopyBack(it.Text); FooterNote("Copied — paste it anywhere");
            };
            return card;
        }

        static T FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d != null && !(d is T)) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as T;
        }

        Grid BuildClipForm()
        {
            var g = new Grid { Visibility = Visibility.Collapsed };
            for (int i = 0; i < 5; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var segWrap = new Border { CornerRadius = new CornerRadius(11), Background = Br("#14FFFFFF"), BorderBrush = Br("#1AFFFFFF"), BorderThickness = new Thickness(1), Padding = new Thickness(3) };
            var seg = new UniformGrid { Columns = 3, Rows = 1 };
            kEmail = new RadioButton { Style = (Style)Application.Current.Resources["Seg"], GroupName = "kind", Content = "Formal email" };
            kLetter = new RadioButton { Style = (Style)Application.Current.Resources["Seg"], GroupName = "kind", Content = "Letter" };
            kNote = new RadioButton { Style = (Style)Application.Current.Resources["Seg"], GroupName = "kind", Content = "Short note" };
            foreach (var k in new[] { kEmail, kLetter, kNote }) { k.FontSize = 11.5; k.Checked += delegate { RefreshLetter(); }; seg.Children.Add(k); }
            segWrap.Child = seg;
            g.Children.Add(segWrap);

            var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition());
            cTo = Box("To (optional) — e.g. Ms. Perera");
            cName = Box("Your name");
            cName.Margin = new Thickness(6, 0, 0, 0);
            cTo.VerticalAlignment = VerticalAlignment.Top; cName.VerticalAlignment = VerticalAlignment.Top;
            cTo.TextChanged += delegate { RefreshLetter(); };
            cName.TextChanged += delegate { RefreshLetter(); };
            Grid.SetColumn(cName, 1);
            row.Children.Add(cTo); row.Children.Add(cName);
            Grid.SetRow(row, 1);
            g.Children.Add(row);

            cOut = new TextBox { Style = (Style)Application.Current.Resources["GlassArea"], Height = 200, Margin = new Thickness(0, 6, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            Grid.SetRow(cOut, 2);
            g.Children.Add(cOut);

            var note = new TextBlock { Text = "Formatted on this PC — nothing is sent anywhere. Edit freely before copying.", FontSize = 11, Foreground = TextLo, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0) };
            Grid.SetRow(note, 3);
            g.Children.Add(note);

            Button copy;
            var btns = FormButtons(out copy, () =>
            {
                clip.CopyBack(cOut.Text);
                data.Settings.SenderName = cName.Text.Trim();
                ScheduleSave();
                HideForm();
                Render();
                FooterNote("Copied — paste it anywhere");
            });
            copy.Content = "Copy";
            Grid.SetRow(btns, 4);
            g.Children.Add(btns);
            return g;
        }

        void OpenClipForm(string text)
        {
            clipSource = text;
            // the editor needs room: grow the widget while it's open, shrink back afterwards
            if (heightBeforeEditor == 0 && Height < 640) { heightBeforeEditor = Height; Height = 640; }
            formHost.Visibility = Visibility.Visible;
            subForm.Visibility = Visibility.Collapsed; todoForm.Visibility = Visibility.Collapsed;
            clipForm.Visibility = Visibility.Visible;
            scroll.Visibility = Visibility.Collapsed;
            formTitle.Text = "FORMAT SELECTED TEXT";
            cTo.Text = "";
            cName.Text = data.Settings.SenderName ?? "";
            var kind = data.Settings.ClipKind ?? "email";
            (kind == "letter" ? kLetter : kind == "note" ? kNote : kEmail).IsChecked = true;
            RefreshLetter();
        }

        void RefreshLetter()
        {
            if (cOut == null || clipSource == null) return;
            string kind = kLetter.IsChecked == true ? "letter" : kNote.IsChecked == true ? "note" : "email";
            data.Settings.ClipKind = kind;
            cOut.Text = LetterFormatter.Format(clipSource, kind, cTo.Text, cName.Text);
        }

        // ------------------------------------------------------------ settings & privacy
        void RenderSettings()
        {
            footerText.Text = "Everything here stays on this PC";
            footerBtn.Visibility = Visibility.Collapsed;

            // Island
            Section("Island");
            list.Children.Add(Toggle("Keep a small pill visible", "Off: the island only appears when there's something to show, then slides away. On: a tiny pill always waits at the bottom of the screen.", data.Settings.ShowPill, on => SetIslandResting(on)));
            list.Children.Add(Toggle("Say hi when I unlock or wake my PC", "A short greeting with what's due today.", !data.Settings.NoHi, on => { data.Settings.NoHi = !on; ScheduleSave(); }));
            var nameBox = Box("Your name (for greetings and letters)");
            nameBox.Text = data.Settings.SenderName ?? "";
            nameBox.Margin = new Thickness(0, 0, 0, 6);
            nameBox.LostFocus += delegate { data.Settings.SenderName = nameBox.Text.Trim(); ScheduleSave(); };
            list.Children.Add(nameBox);
            var tests = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            tests.Children.Add(SmallBtn("Test reminder", () => island.Show(new IslandMsg { Title = "Netflix renews tomorrow", Body = "$15.49 · Monthly", Source = "Subscription", Glyph = "" })));
            tests.Children.Add(SmallBtn("Test finish", () => island.Done("Build finished")));
            tests.Children.Add(SmallBtn("Test hello", () => { lastHi = DateTime.MinValue; SayHi(); }));
            tests.Children.Add(SmallBtn("Test progress", () => DemoProgress()));
            list.Children.Add(tests);

            // Island placement
            Section("Island placement");
            list.Children.Add(Info("Tap where the island should appear. Top-center looks most like a phone's dynamic island."));
            list.Children.Add(PlacementPicker());
            var gaps = new WrapPanel { Margin = new Thickness(0, 2, 0, 6) };
            double curGap = data.Settings.IslandPos == null ? 12 : data.Settings.IslandGap;
            foreach (var g in new[] { Tuple.Create("Snug", 4.0), Tuple.Create("Normal", 12.0), Tuple.Create("Roomy", 32.0) })
            {
                var gg = g;
                gaps.Children.Add(StyleChip(gg.Item1 + " to the edge", accentA, accentB, Math.Abs(curGap - gg.Item2) < 0.5, () => SetPlacement(data.Settings.IslandPos ?? "bottom", gg.Item2)));
            }
            list.Children.Add(gaps);

            // Island style
            Section("Island style");
            list.Children.Add(Info("A solid black island with one accent colour, also used for the app's switches and buttons. Pick one, or choose your own."));
            var styles = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            string cur = data.Settings.IslandTheme ?? "Violet";
            foreach (var p in IslandTheme.Presets)
            {
                var preset = p;
                styles.Children.Add(StyleChip(preset.Name, preset.A, preset.B, cur == preset.Name, () => { data.Settings.IslandTheme = preset.Name; ThemeChanged(); }));
            }
            var ca = Hex(data.Settings.ThemeA, Color.FromRgb(139, 92, 246));
            styles.Children.Add(StyleChip("Custom", ca, ca, cur == "Custom", () => { data.Settings.IslandTheme = "Custom"; ThemeChanged(); }));
            list.Children.Add(styles);
            if (cur == "Custom")
            {
                list.Children.Add(SwatchRow("Accent", data.Settings.ThemeA ?? "#8B5CF6", h => { data.Settings.ThemeA = h; data.Settings.ThemeB = h; ThemeChanged(); }));
            }

            // Live activities
            Section("Live progress on the island");
            list.Children.Add(Toggle("Downloads", "Shows files downloading in your browser (Chrome, Edge, Firefox) with size and speed, then \"Downloaded\". Browsers don't share the total size, so there's no %.", !data.Settings.NoDownloads, on =>
            {
                data.Settings.NoDownloads = !on; downloads.Enabled = on; ScheduleSave();
            }));
            bool bl = BlenderInstalled();
            list.Children.Add(Info("Blender renders: shows % done, the frame, and wiggles when the render finishes. " + (bl ? "Installed." : "Not installed yet.")));
            var bw = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            bw.Children.Add(SmallBtn(bl ? "Reinstall for Blender" : "Add to Blender", () => { FooterNote(InstallBlender(true)); Render(); }));
            if (bl) bw.Children.Add(SmallBtn("Remove from Blender", () => { FooterNote(InstallBlender(false)); Render(); }));
            list.Children.Add(bw);
            list.Children.Add(Info("Claude Code: tokens used on this PC, read from Claude Code's own logs (cache reads not counted). Your plan's real limit isn't stored on your PC, so \"left\" is an estimate against the budget you set below. " + usage.Summary(data.Settings.ClaudeBudget) + "."));
            var budgetBox = Box("5-hour budget in tokens (optional), e.g. 2000000");
            budgetBox.Text = data.Settings.ClaudeBudget > 0 ? data.Settings.ClaudeBudget.ToString() : "";
            budgetBox.Margin = new Thickness(0, 0, 0, 6);
            budgetBox.LostFocus += delegate
            {
                long b; data.Settings.ClaudeBudget = long.TryParse(new string(budgetBox.Text.Where(char.IsDigit).ToArray()), out b) ? b : 0; ScheduleSave();
            };
            list.Children.Add(budgetBox);
            var cw2 = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            cw2.Children.Add(SmallBtn("Show Claude usage now", () => ShowUsage()));
            list.Children.Add(cw2);
            list.Children.Add(Info("Other apps (Antigravity, WhatsApp…) appear through Connected apps below; messages that say something finished or failed get the finish effect. Any program can also report progress with --progress (see README)."));

            // Task-done hook
            Section("When a task finishes");
            list.Children.Add(Info("Any script or tool can tell the island it's done by running this command. It only works from your own Windows account on this PC — there's no network connection involved."));
            string exe = "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"";
            list.Children.Add(CopyRow(exe + " --done \"Build finished\""));
            list.Children.Add(Info("Or watch a program and wiggle when it closes:"));
            list.Children.Add(CopyRow(exe + " --watch node \"Dev server stopped\""));

            // Connected apps
            Section("Connected apps");
            list.Children.Add(Toggle("Show notifications from my apps", "Off by default. Reads Windows' own notification list (read-only). Windows asks you for permission first. Notification text is shown, then forgotten.", feed.Settings.FeedOn, on =>
            {
                feed.Settings.FeedOn = on; feed.Save();
                if (on) feed.Start(); else { feed.RestoreAllPopups(); feed.Stop(); feed.Status = "Off"; }
                Render();
            }));
            if (feed.Settings.FeedOn)
            {
                list.Children.Add(Info("Status: " + feed.Status));
                list.Children.Add(Toggle("Island only for every app I turn on", "Closes Windows' own pop-up for every app shown on the island, so you see each message once, on the island.", feed.Settings.QuietAll, on => { feed.SetQuietAll(on); Render(); }));
                list.Children.Add(Info("Only apps installed and signed in on this PC can show up. Pick which ones may appear on the island:"));
                foreach (var s in Feed.Services)
                {
                    var svc = s;
                    bool seen = feed.Settings.Seen.Any(a => svc.Is(a)) || feed.IsInstalled(svc.Key);
                    list.Children.Add(AppRow(svc.Key, svc.Label, seen ? "Found on this PC" : "Not seen yet. " + svc.Hint,
                        AppIcons.Get(feed.AppsFor(svc.Key).Concat(svc.Match).ToArray()), svc.Color, svc.Label));
                }
                var others = feed.Settings.Seen.Where(a => Feed.ServiceFor(a) == null).OrderBy(a => a).ToList();
                if (others.Count > 0)
                {
                    list.Children.Add(Info("Other apps seen on this PC:"));
                    foreach (var a in others)
                    {
                        var app = a;
                        list.Children.Add(AppRow(app, app, app == "Google Chrome" || app == "Microsoft Edge" ? "Website notifications from tabs (sites aren't named separately)" : "App on this PC",
                            AppIcons.Get(app), Color.FromRgb(120, 130, 160), app));
                    }
                }
            }

            // Gmail direct sign-in
            Section("Gmail sign-in (advanced, optional)");
            list.Children.Add(Info("Connect Gmail directly with Google's official sign-in. You sign in on Google's page; this app never sees your password and only reads sender + subject. Needs a Google OAuth client ID from RUBEN. Status: " + gmail.Status));
            if (gmail.Connected)
            {
                var w = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
                w.Children.Add(SmallBtn("Disconnect Gmail", () => gmail.Disconnect()));
                list.Children.Add(w);
            }
            else
            {
                var id = Box("Google OAuth client ID");
                id.Text = gmail.S.ClientId ?? "";
                var sec = Box("Client secret (from the same page)");
                sec.Text = gmail.S.ClientSecret ?? "";
                sec.Margin = new Thickness(0, 6, 0, 0);
                list.Children.Add(id); list.Children.Add(sec);
                var w = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
                w.Children.Add(SmallBtn("Sign in with Google", () => gmail.Connect(id.Text, sec.Text)));
                list.Children.Add(w);
            }

            // Clipboard
            Section("Clipboard");
            list.Children.Add(Toggle("Save clipboard history", "Copied text is kept encrypted on this PC (last " + ClipWatcher.MaxItems + " items). Text from password managers is never saved.", !clip.Paused, on =>
            {
                clip.Paused = !on; data.Settings.ClipPaused = clip.Paused; ScheduleSave(); Render();
            }));
            var cw = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            cw.Children.Add(SmallBtn("Delete clipboard history", () => { clip.Clear(); FooterNote("Clipboard history deleted"); }));
            list.Children.Add(cw);

            Section("Where your data lives");
            list.Children.Add(Info("Clipboard history, app choices and Gmail sign-in: encrypted with Windows (DPAPI) in your private AppData folder, readable only by your Windows account. Subscriptions and to-dos: data.json next to the app. No RUBEN server — nothing is uploaded."));
        }

        // One connected app: logo, name, "show on island" switch, and (once on) "hide Windows' own pop-up".
        UIElement AppRow(string key, string title, string sub, ImageSource logo, Color color, string label)
        {
            bool on = feed.Settings.Enabled.Contains(key);
            var card = new Border { CornerRadius = new CornerRadius(12), Background = CardBg, BorderBrush = CardStroke, BorderThickness = new Thickness(1), Padding = new Thickness(9, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top, BorderBrush = Br("#FF2A2A2E"), BorderThickness = new Thickness(1) };
            if (logo != null)
            {
                badge.Background = Br("#FF1C1C1F");
                var img = new Image { Source = logo, Width = 34, Height = 34, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                badge.Child = img;
            }
            else
            {
                badge.Background = new LinearGradientBrush(color, Color.FromRgb((byte)(color.R * 0.7), (byte)(color.G * 0.7), (byte)(color.B * 0.7)), 45);
                // app not on this PC yet: brand-coloured tile with a matching symbol
                var svcG = Feed.Services.FirstOrDefault(x => x.Key == key);
                badge.Background = new SolidColorBrush(color);
                badge.Child = new TextBlock { Text = svcG != null ? svcG.Glyph : label.Substring(0, 1).ToUpperInvariant(), FontFamily = svcG != null ? new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") : FontFamily, FontSize = svcG != null ? 20 : 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            }
            g.Children.Add(badge);

            var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = TextHi, TextTrimming = TextTrimming.CharacterEllipsis });
            p.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = TextLo, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            if (on && Feed.CanQuiet(key))
            {
                bool quiet = feed.IsQuiet(key);
                var q = new CheckBox { Style = (Style)Application.Current.Resources["Round"], IsChecked = quiet, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), LayoutTransform = new ScaleTransform(0.8, 0.8) };
                var qRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Windows stops showing its own pop-up for this app, so you only see it on the island. It still collects in Windows' notification center." };
                qRow.Children.Add(q);
                qRow.Children.Add(new TextBlock { Text = feed.IsInstalled(key) ? "Island only (hide Windows pop-up)" : "Island only (applies once this app is installed)", FontSize = 11.5, Foreground = TextMid, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                if (feed.Settings.QuietAll) { q.IsEnabled = false; qRow.IsEnabled = false; qRow.Opacity = 0.6; }
                q.Click += delegate { feed.SetQuiet(key, q.IsChecked == true); };
                qRow.MouseLeftButtonUp += (s, e) => { if (FindParent<CheckBox>((DependencyObject)e.OriginalSource) != null) return; q.IsChecked = q.IsChecked != true; feed.SetQuiet(key, q.IsChecked == true); };
                p.Children.Add(qRow);
            }
            Grid.SetColumn(p, 1);
            g.Children.Add(p);

            var chk = new CheckBox { Style = (Style)Application.Current.Resources["Round"], IsChecked = on, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 6, 0, 0), ToolTip = "Show this app on the island" };
            chk.Click += delegate
            {
                SetSource(key, chk.IsChecked == true);
                if (chk.IsChecked != true && feed.IsQuiet(key)) feed.SetQuiet(key, false);   // turning an app off gives Windows its pop-ups back
                Render();
            };
            Grid.SetColumn(chk, 2);
            g.Children.Add(chk);
            card.Child = g;
            return card;
        }

        void ThemeChanged()
        {
            ScheduleSave();
            ApplyIslandTheme();
            Render();
            island.Show(new IslandMsg { Title = "This is your island", Body = "Accent: " + (data.Settings.IslandTheme ?? "Violet"), Source = "Preview", Glyph = "\uE790", Seconds = 3 });
        }

        void DemoProgress()
        {
            double p = 0;
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += delegate
            {
                p += 0.04;
                if (p >= 1) { t.Stop(); island.EndActivity("demo", "Render finished — demo", "Took 6 s", false); return; }
                island.SetActivity(new IslandActivity { Id = "demo", Title = "Rendering demo scene", Detail = "Frame " + (int)(p * 120 + 1) + " of 120 · Blender", Progress = p, Glyph = "\uE7F4", Logo = AppIcons.Get("Blender") });
            };
            t.Start();
        }

        UIElement StyleChip(string name, Color a, Color b, bool selected, Action pick)
        {
            var chip = new Border
            {
                CornerRadius = new CornerRadius(14), Padding = new Thickness(5, 5, 10, 5), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
                Background = selected ? Br("#FF1F1F23") : Br("#FF151517"), BorderThickness = new Thickness(1.5),
                BorderBrush = selected ? new SolidColorBrush(a) : (Brush)Br("#FF26262A")
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(2, 0, 7, 0), Background = new SolidColorBrush(a), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(dot);
            sp.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = TextHi, VerticalAlignment = VerticalAlignment.Center });
            chip.Child = sp;
            chip.MouseLeftButtonUp += delegate { pick(); };
            return chip;
        }

        UIElement SwatchRow(string label, string current, Action<string> pick)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = label, Width = 56, FontSize = 11.5, Foreground = TextMid, VerticalAlignment = VerticalAlignment.Center });
            foreach (var h in Swatches)
            {
                var hex = h;
                bool sel = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase);
                var sw = new Border
                {
                    Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 5, 0), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(Hex(hex, Colors.Gray)), BorderThickness = new Thickness(sel ? 2 : 1),
                    BorderBrush = sel ? Brushes.White : Br("#40FFFFFF"), ToolTip = hex
                };
                sw.MouseLeftButtonUp += delegate { pick(hex); };
                row.Children.Add(sw);
            }
            return row;
        }

        void SetSource(string key, bool on)
        {
            feed.Settings.Enabled.Remove(key);
            if (on) feed.Settings.Enabled.Add(key);
            feed.ApplyBanners();   // saves; also gives Windows its pop-up back when an app is turned off
        }

        // Section header with a small coloured icon tile (like phone settings).
        static readonly Dictionary<string, Tuple<string, uint, uint>> SectionLook = new Dictionary<string, Tuple<string, uint, uint>>
        {
            { "Island", Tuple.Create("\uEA8F", 0x8B5CF6u, 0x6D28D9u) },
            { "Island placement", Tuple.Create("\uE81D", 0x3B82F6u, 0x1D4ED8u) },
            { "Island style", Tuple.Create("\uE790", 0xEC4899u, 0xBE185Du) },
            { "Live progress on the island", Tuple.Create("\uE916", 0xF97316u, 0xC2410Cu) },
            { "When a task finishes", Tuple.Create("\uE73E", 0x22C55Eu, 0x15803Du) },
            { "Connected apps", Tuple.Create("\uE8F2", 0x14B8A6u, 0x0F766Eu) },
            { "Gmail sign-in (advanced, optional)", Tuple.Create("\uE715", 0xEF4444u, 0xB91C1Cu) },
            { "Clipboard", Tuple.Create("\uE77F", 0x6366F1u, 0x4338CAu) },
            { "Where your data lives", Tuple.Create("\uE72E", 0x64748Bu, 0x334155u) },
        };

        void Section(string title)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, list.Children.Count == 0 ? 2 : 14, 0, 7) };
            Tuple<string, uint, uint> look;
            if (SectionLook.TryGetValue(title, out look))
            {
                row.Children.Add(new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 8, 0),
                    Background = new SolidColorBrush(Rgb(look.Item2)),
                    Child = new TextBlock { Text = look.Item1, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                });
            }
            row.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = TextMid, VerticalAlignment = VerticalAlignment.Center });
            list.Children.Add(row);
        }

        static Color Rgb(uint v) { return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v); }
        static Color Lift(Color c, double f) { return Color.FromRgb((byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f)); }

        void SetPlacement(string pos, double gap)
        {
            data.Settings.IslandPos = pos; data.Settings.IslandGap = gap;
            island.SetPlacement(pos, gap);
            ScheduleSave();
            Render();
            island.Show(new IslandMsg { Title = "The island lives here now", Body = "Change it any time in Settings", Source = "Placement", Glyph = "\uE81D", Accent = accentA, Seconds = 3 });
        }

        // A mini screen: tap one of six spots to place the island.
        UIElement PlacementPicker()
        {
            string cur = data.Settings.IslandPos ?? "bottom";
            var screen = new Border
            {
                Width = 236, Height = 134, CornerRadius = new CornerRadius(12), Margin = new Thickness(2, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left,
                BorderBrush = Br("#FF2A2A2E"), BorderThickness = new Thickness(1.5),
                Background = Br("#FF151517")
            };
            var g = new Grid { Margin = new Thickness(8) };
            // taskbar hint
            g.Children.Add(new Border { Height = 7, CornerRadius = new CornerRadius(3.5), Background = Br("#FF26262A"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(40, 0, 40, -3) });
            foreach (var pos in new[] { "top-left", "top", "top-right", "bottom-left", "bottom", "bottom-right" })
            {
                var spot = pos;
                bool sel = spot == cur;
                var dot = new Border
                {
                    Width = sel ? 58 : 46, Height = sel ? 16 : 12, CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand,
                    VerticalAlignment = spot.StartsWith("top") ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                    HorizontalAlignment = spot.EndsWith("left") ? HorizontalAlignment.Left : spot.EndsWith("right") ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                    Margin = new Thickness(4, 6, 4, 10),
                    Background = sel ? (Brush)Brushes.Black : Br("#FF1C1C1F"),
                    BorderBrush = sel ? (Brush)new SolidColorBrush(accentA) : Br("#FF3F3F46"),
                    BorderThickness = new Thickness(sel ? 1.5 : 1),
                    ToolTip = spot == "top" ? "Top center" : spot == "bottom" ? "Bottom center" : char.ToUpper(spot[0]) + spot.Substring(1).Replace("-", " ")
                };
                dot.MouseEnter += delegate { if (!sel) dot.Background = Br("#FF2A2A2E"); };
                dot.MouseLeave += delegate { if (!sel) dot.Background = Br("#FF1C1C1F"); };
                dot.MouseLeftButtonUp += delegate { SetPlacement(spot, data.Settings.IslandPos == null ? 12 : data.Settings.IslandGap); };
                g.Children.Add(dot);
            }
            screen.Child = g;
            return screen;
        }

        UIElement Info(string text)
        {
            return new TextBlock { Text = text, FontSize = 11.5, Foreground = TextLo, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 6) };
        }

        Button SmallBtn(string text, Action a)
        {
            var b = new Button { Style = (Style)Application.Current.Resources["GlassBtn"], Content = text, Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
            b.Click += delegate { a(); };
            return b;
        }

        UIElement CopyRow(string text)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tb = new TextBox { Style = (Style)Application.Current.Resources["GlassBox"], Text = text, IsReadOnly = true, FontSize = 11, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
            g.Children.Add(tb);
            var b = SmallBtn("Copy", () => { clip.CopyBack(text); FooterNote("Command copied"); });
            b.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(b, 1);
            g.Children.Add(b);
            return g;
        }

        UIElement Toggle(string title, string sub, bool value, Action<bool> changed)
        {
            var card = new Border { CornerRadius = new CornerRadius(12), Background = CardBg, BorderBrush = CardStroke, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var chk = new CheckBox { Style = (Style)Application.Current.Resources["Round"], IsChecked = value, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0), IsHitTestVisible = false };
            g.Children.Add(chk);
            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = TextHi, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(sub)) p.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = TextLo, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(p, 1);
            g.Children.Add(p);
            card.Child = g;
            card.MouseEnter += delegate { card.Background = CardBgHover; };
            card.MouseLeave += delegate { card.Background = CardBg; };
            card.MouseLeftButtonUp += delegate { chk.IsChecked = chk.IsChecked != true; changed(chk.IsChecked == true); };
            return card;
        }
    }
}
