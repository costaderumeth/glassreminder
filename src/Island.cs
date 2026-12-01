// The "island": a dark dynamic-island at the bottom-center of the screen.
// - Messages: slides up, expands to show one message, slides away.
// - Live activities: downloads, renders, builds… stay expanded with a progress bar that updates in place.
// - Finished tasks: a gentle pop, a ripple ring and a check mark that draws itself.
// - Placement: bottom or top, center or a corner (Settings > Island placement).
// - Themes: black body with a colored gradient glow/rim; users pick a preset or their own two colors.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace GlassReminders
{
    public class IslandMsg
    {
        public string Title, Body, Source, Glyph;
        public ImageSource Logo;   // real app logo, when we have one
        public Color Accent = Color.FromRgb(150, 120, 255);
        public double Seconds = 6;
        public bool Wiggle;
        public Action OnClick;
    }

    // Something in progress: a download, a Blender render, a build, Claude working…
    public class IslandActivity
    {
        public string Id, Title, Detail, Glyph;
        public double Progress = -1;          // 0..1, or -1 when the total isn't known
        public ImageSource Logo;
        public Color Accent = Color.FromRgb(150, 120, 255);
        public DateTime Updated, SnoozedUntil;
        public double StaleMinutes = 3;       // forget it if it stops reporting this long (Claude can think for a long time)
    }

    public class IslandTheme
    {
        public string Name; public Color A, B;   // the two gradient colors
        public IslandTheme(string name, uint a, uint b) { Name = name; A = C(a); B = C(b); }
        static Color C(uint v) { return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v); }

        public static readonly IslandTheme[] Presets =
        {
            new IslandTheme("Violet", 0x8B5CF6, 0x8B5CF6),   // default
            new IslandTheme("Blue",   0x3B82F6, 0x3B82F6),
            new IslandTheme("Pink",   0xEC4899, 0xEC4899),
            new IslandTheme("Orange", 0xF97316, 0xF97316),
            new IslandTheme("Green",  0x22C55E, 0x22C55E),
            new IslandTheme("Teal",   0x14B8A6, 0x14B8A6),
            new IslandTheme("White",  0xE4E4E7, 0xE4E4E7),
        };
    }

    public class Island : Window
    {
        const double W = 620, H = 230;              // window canvas (transparent, click-through outside the pill)
        const double RestW = 120, RestH = 26;       // resting pill
        const double OpenW = 510, OpenH = 92;       // expanded pill
        const double HideDist = 170;                // how far it slides to hide

        readonly Grid holder;
        readonly Border pill, glow, ripple, tintA, tintB, track, fill, iconBg, badge;
        readonly Grid content, progressRow;
        readonly TextBlock icon, title, body, source;
        readonly System.Windows.Shapes.Path check;
        readonly Image logoImg = new Image { Width = 46, Height = 46, Stretch = Stretch.Uniform };
        readonly TranslateTransform slide = new TranslateTransform(0, 0);
        readonly TranslateTransform sweep = new TranslateTransform(0, 0);
        readonly ScaleTransform pop = new ScaleTransform(1, 1);
        readonly ScaleTransform rippleScale = new ScaleTransform(1, 1);
        readonly ScaleTransform badgeScale = new ScaleTransform(0, 0);
        readonly BlurEffect contentBlur = new BlurEffect { Radius = 0 };
        readonly Queue<IslandMsg> queue = new Queue<IslandMsg>();
        readonly Dictionary<string, IslandActivity> acts = new Dictionary<string, IslandActivity>();
        readonly DispatcherTimer holdTimer = new DispatcherTimer(), fsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        IslandMsg current;
        IslandActivity shownAct;
        bool busy, shown, hovering, fullscreenHidden, sweeping;
        bool resting = true;
        string placement = "bottom";   // bottom | top | bottom-left | bottom-right | top-left | top-right
        double gap = 12;               // distance from the screen edge
        IntPtr hwnd;
        Color themeA = Color.FromRgb(139, 92, 246), themeB = Color.FromRgb(236, 72, 153);

        public event Action RestClicked;
        public event Action HideRequested;

        bool AtTop { get { return placement.StartsWith("top"); } }
        double Hidden { get { return AtTop ? -HideDist : HideDist; } }

        public bool Resting
        {
            get { return resting; }
            set { resting = value; if (!busy) { if (resting) SlideIn(null); else SlideOut(null); } }
        }

        public Island()
        {
            Title = "Glass Reminders Island";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            Background = Brushes.Transparent; ShowInTaskbar = false; Topmost = true; ShowActivated = false;
            Width = W; Height = H;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            var root = new Grid { ClipToBounds = true };
            holder = new Grid { RenderTransformOrigin = new Point(0.5, 0.5) };
            var tg = new TransformGroup();
            tg.Children.Add(pop); tg.Children.Add(slide);
            holder.RenderTransform = tg;

            // soft colored light behind the island (finish effect)
            glow = new Border { CornerRadius = new CornerRadius(999), Opacity = 0, IsHitTestVisible = false, Margin = new Thickness(-8), Effect = new BlurEffect { Radius = 22 } };
            holder.Children.Add(glow);
            // ring that ripples outward when something finishes
            ripple = new Border { Opacity = 0, IsHitTestVisible = false, BorderThickness = new Thickness(2), RenderTransform = rippleScale, RenderTransformOrigin = new Point(0.5, 0.5) };
            holder.Children.Add(ripple);

            pill = new Border
            {
                Width = RestW, Height = RestH, CornerRadius = new CornerRadius(RestH / 2),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                Background = Brushes.Black,   // solid black, like the real island
                Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 5, Direction = 270, Opacity = 0.55, Color = Colors.Black }
            };
            var inner = new Grid();
            tintA = new Border { IsHitTestVisible = false };
            tintB = new Border { IsHitTestVisible = false };
            inner.Children.Add(tintA); inner.Children.Add(tintB);

            content = new Grid { Margin = new Thickness(14, 0, 24, 0), Opacity = 0, Width = OpenW - 40, HorizontalAlignment = HorizontalAlignment.Left };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition());

            // icon tile: app logo on a rounded "app icon" tile, or a glyph in a colored circle
            var iconWrap = new Grid { Width = 64, Height = 64, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            iconBg = new Border { CornerRadius = new CornerRadius(32), BorderThickness = new Thickness(1) };
            icon = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(logoImg, BitmapScalingMode.HighQuality);
            check = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M20,33 L28.5,41.5 L45,24"), Stroke = Brushes.White, StrokeThickness = 4.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                StrokeDashArray = new DoubleCollection { 9, 9 }, StrokeDashOffset = 0, Visibility = Visibility.Collapsed
            };
            var iconHost = new Grid();
            iconHost.Children.Add(icon); iconHost.Children.Add(logoImg); iconHost.Children.Add(check);
            iconBg.Child = iconHost;
            iconWrap.Children.Add(iconBg);
            // small green check that pops onto an app logo when its task finishes
            badge = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -4, -4), Background = new SolidColorBrush(Color.FromRgb(52, 199, 89)), BorderBrush = Brushes.Black, BorderThickness = new Thickness(2),
                RenderTransform = badgeScale, RenderTransformOrigin = new Point(0.5, 0.5), Visibility = Visibility.Collapsed,
                Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            iconWrap.Children.Add(badge);
            content.Children.Add(iconWrap);

            var texts = new Grid { VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 3; i++) texts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            texts.ColumnDefinitions.Add(new ColumnDefinition());
            texts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            title = new TextBlock { FontSize = 16.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(250, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI") };
            source = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            body = new TextBlock { FontSize = 14, Foreground = new SolidColorBrush(Color.FromArgb(185, 255, 255, 255)), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            Grid.SetColumn(source, 1); Grid.SetRow(body, 1); Grid.SetColumnSpan(body, 2);
            texts.Children.Add(title); texts.Children.Add(source); texts.Children.Add(body);

            progressRow = new Grid { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)), ClipToBounds = true };
            fill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0, RenderTransform = sweep };
            track.Child = fill;
            progressRow.Children.Add(track);
            Grid.SetRow(progressRow, 2); Grid.SetColumnSpan(progressRow, 2);
            texts.Children.Add(progressRow);
            Grid.SetColumn(texts, 1);
            content.Children.Add(texts);
            inner.Children.Add(content);
            pill.Child = inner;
            holder.Children.Add(pill);
            root.Children.Add(holder);
            Content = root;
            ApplyTheme(themeA, themeB);
            SetPlacement(placement, gap);

            // capsule shape: corner radius always = half the current height (also while morphing)
            pill.SizeChanged += delegate
            {
                double h = pill.ActualHeight, w = pill.ActualWidth;
                pill.CornerRadius = new CornerRadius(h / 2);
                glow.CornerRadius = new CornerRadius(h / 2 + 8);
                ripple.CornerRadius = new CornerRadius(h / 2);
                ripple.Width = w; ripple.Height = h;
                inner.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, w - 2), Math.Max(0, h - 2)), Math.Max(0, h / 2 - 1), Math.Max(0, h / 2 - 1));
            };
            pill.MouseEnter += delegate { hovering = true; };
            pill.MouseLeave += delegate { hovering = false; if (current != null && !holdTimer.IsEnabled) holdTimer.Start(); };
            pill.MouseLeftButtonUp += delegate
            {
                if (current != null)
                {
                    var act = current.OnClick;
                    holdTimer.Stop(); Collapse();
                    if (act != null) act();
                }
                else if (shownAct != null)
                {
                    shownAct.SnoozedUntil = DateTime.Now.AddSeconds(45);   // tuck a live activity away for a bit
                    shownAct = null;
                    Collapse();
                }
                else if (RestClicked != null) RestClicked();
            };
            var cm = new ContextMenu();
            var hide = new MenuItem { Header = "Hide the resting pill" };
            hide.Click += delegate { if (HideRequested != null) HideRequested(); };
            cm.Items.Add(hide);
            pill.ContextMenu = cm;

            holdTimer.Tick += delegate { if (hovering) return; holdTimer.Stop(); Collapse(); };
            fsTimer.Tick += delegate { CheckFullscreen(); DropStale(); };
            track.SizeChanged += delegate { if (shownAct != null) SetBar(shownAct.Progress, false); };
            SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(this).Handle;
                int ex = GetWindowLong(hwnd, -20);
                SetWindowLong(hwnd, -20, ex | 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/);
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => Dispatcher.BeginInvoke(new Action(Place));
            Loaded += delegate { slide.Y = resting ? 0 : Hidden; shown = resting; fsTimer.Start(); };
        }

        // ------------------------------------------------------------ placement
        public void SetPlacement(string pos, double distance)
        {
            placement = string.IsNullOrEmpty(pos) ? "bottom" : pos;
            gap = Math.Max(0, Math.Min(80, distance));
            holder.VerticalAlignment = AtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            holder.HorizontalAlignment = placement.EndsWith("left") ? HorizontalAlignment.Left : placement.EndsWith("right") ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            double side = holder.HorizontalAlignment == HorizontalAlignment.Center ? 0 : gap + 8;
            holder.Margin = new Thickness(holder.HorizontalAlignment == HorizontalAlignment.Left ? side : 0, AtTop ? gap : 0, holder.HorizontalAlignment == HorizontalAlignment.Right ? side : 0, AtTop ? 0 : gap);
            Place();
            if (!shown) { slide.BeginAnimation(TranslateTransform.YProperty, null); slide.Y = Hidden; }
        }

        void Place()
        {
            var wa = SystemParameters.WorkArea;
            Left = placement.EndsWith("left") ? wa.Left : placement.EndsWith("right") ? wa.Right - W : wa.Left + (wa.Width - W) / 2;
            Top = AtTop ? wa.Top : wa.Bottom - H;
        }

        // ------------------------------------------------------------ theme
        public void ApplyTheme(Color a, Color b)
        {
            themeA = a; themeB = b;
            tintA.Background = null; tintB.Background = null;          // flat: no coloured glow inside
            pill.BorderBrush = new SolidColorBrush(Color.FromRgb(30, 30, 33));
            fill.Background = new SolidColorBrush(a);                   // progress bar in the accent colour
        }

        // ------------------------------------------------------------ public: messages
        public void Show(IslandMsg m)
        {
            queue.Enqueue(m);
            if (!busy || (current == null && shownAct != null)) Next();
        }

        public void Done(string label)
        {
            Show(new IslandMsg { Title = string.IsNullOrEmpty(label) ? "Task finished" : label, Body = "Finished " + DateTime.Now.ToString("h:mm tt"), Source = "Done", Glyph = "", Accent = Color.FromRgb(52, 199, 89), Wiggle = true, Seconds = 5 });
        }

        // ------------------------------------------------------------ public: live activities
        public void SetActivity(IslandActivity a)
        {
            IslandActivity old;
            if (acts.TryGetValue(a.Id, out old)) a.SnoozedUntil = old.SnoozedUntil;
            a.Updated = DateTime.Now;
            acts[a.Id] = a;
            if (shownAct != null && shownAct.Id == a.Id) { shownAct = a; Fill(a); }
            else if (!busy) Next();
        }

        public bool HasActivity(string id) { return acts.ContainsKey(id); }

        // Ends an activity; shows a "finished" message (with the finish effect) unless doneTitle is null.
        public void EndActivity(string id, string doneTitle, string doneBody, bool failed)
        {
            IslandActivity a;
            if (!acts.TryGetValue(id, out a)) a = null;
            acts.Remove(id);
            if (doneTitle != null)
                Show(new IslandMsg
                {
                    Title = doneTitle, Body = doneBody ?? ("Finished " + DateTime.Now.ToString("h:mm tt")),
                    Source = failed ? "Failed" : "Done", Glyph = failed ? "" : "", Logo = a != null ? a.Logo : null,
                    Accent = failed ? Color.FromRgb(255, 69, 58) : Color.FromRgb(52, 199, 89), Wiggle = true, Seconds = 5
                });
            else if (shownAct != null && shownAct.Id == id) { shownAct = null; Collapse(); }
        }

        IslandActivity PickActivity()
        {
            return acts.Values.Where(x => x.SnoozedUntil < DateTime.Now).OrderByDescending(x => x.Updated).FirstOrDefault();
        }

        void DropStale()
        {
            foreach (var a in acts.Values.Where(x => (DateTime.Now - x.Updated).TotalMinutes > x.StaleMinutes).ToList()) EndActivity(a.Id, null, null, false);
            if (!busy && acts.Count > 0) Next();
        }

        // ------------------------------------------------------------ sequence
        void Next()
        {
            if (queue.Count == 0)
            {
                current = null;
                var act = PickActivity();
                if (act != null)
                {
                    busy = true;
                    if (shownAct == null || shownAct.Id != act.Id) ShowActivity(act);
                    return;
                }
                busy = false; shownAct = null;
                if (!resting || fullscreenHidden) SlideOut(null);
                return;
            }
            busy = true;
            shownAct = null;
            var m = queue.Dequeue();
            if (fullscreenHidden) fullscreenHidden = false;   // a real message always shows
            SlideIn(() => Expand(m));
        }

        void SetIcon(string glyph, ImageSource logo, Color accent)
        {
            icon.Text = glyph ?? "";
            logoImg.Source = logo;
            logoImg.Visibility = logo != null ? Visibility.Visible : Visibility.Collapsed;
            icon.Visibility = logo != null ? Visibility.Collapsed : Visibility.Visible;
            check.Visibility = Visibility.Collapsed;
            badge.Visibility = Visibility.Collapsed;
            if (logo != null)
            {
                // app-icon tile: rounded square, soft glass behind the real logo
                iconBg.CornerRadius = new CornerRadius(18);
                iconBg.Background = new SolidColorBrush(Color.FromRgb(28, 28, 31));
                iconBg.BorderBrush = new SolidColorBrush(Color.FromRgb(42, 42, 46));
            }
            else
            {
                iconBg.CornerRadius = new CornerRadius(32);
                iconBg.Background = new SolidColorBrush(accent);
                iconBg.BorderBrush = Brushes.Transparent;
            }
        }

        void Expand(IslandMsg m)
        {
            current = m;
            progressRow.Visibility = Visibility.Collapsed;
            StopSweep();
            title.Text = m.Title ?? "";
            body.Text = (m.Body ?? "").Replace("\r", " ").Replace("\n", " ");
            body.Visibility = string.IsNullOrEmpty(body.Text) ? Visibility.Collapsed : Visibility.Visible;
            source.Text = m.Source ?? "";
            SetIcon(m.Glyph, m.Logo, m.Accent);
            bool finish = m.Wiggle;
            if (finish && m.Logo == null) { icon.Visibility = Visibility.Collapsed; check.Visibility = Visibility.Visible; check.StrokeDashOffset = 9; }
            Morph(OpenW, OpenH, true, () =>
            {
                Reveal();
                if (finish) Celebrate(m.Accent, m.Logo != null);
                holdTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, m.Seconds));
                holdTimer.Start();
            });
        }

        void ShowActivity(IslandActivity a)
        {
            shownAct = a;
            current = null;
            if (fullscreenHidden) fullscreenHidden = false;
            content.Opacity = 0;
            SlideIn(() =>
            {
                Fill(a);
                Morph(OpenW, OpenH, true, Reveal);
            });
        }

        void Fill(IslandActivity a)
        {
            progressRow.Visibility = Visibility.Visible;
            title.Text = a.Title ?? "";
            body.Text = a.Detail ?? "";
            body.Visibility = string.IsNullOrEmpty(body.Text) ? Visibility.Collapsed : Visibility.Visible;
            source.Text = a.Progress >= 0 ? Math.Round(a.Progress * 100) + "%" : "";
            SetIcon(a.Glyph ?? "", a.Logo, a.Accent);
            SetBar(a.Progress, true);
        }

        void SetBar(double p, bool animate)
        {
            double w = track.ActualWidth;
            if (w <= 0) return;
            if (p < 0)
            {
                fill.BeginAnimation(WidthProperty, null);
                fill.Width = w * 0.3;
                if (!sweeping)
                {
                    sweeping = true;
                    sweep.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-w * 0.3, w, TimeSpan.FromMilliseconds(1400)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
                }
                return;
            }
            StopSweep();
            double target = Math.Max(6, w * Math.Min(1, p));
            if (animate) fill.BeginAnimation(WidthProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else { fill.BeginAnimation(WidthProperty, null); fill.Width = target; }
        }

        void StopSweep()
        {
            if (!sweeping) return;
            sweeping = false;
            sweep.BeginAnimation(TranslateTransform.XProperty, null);
            sweep.X = 0;
        }

        // Text fades in once the island has opened.
        void Reveal()
        {
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }

        void Collapse()
        {
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(110)));
            contentBlur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(6, TimeSpan.FromMilliseconds(110)));
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            t.Tick += delegate { t.Stop(); current = null; Morph(RestW, RestH, false, () => { shownAct = null; Next(); }); };
            t.Start();
        }

        void SlideIn(Action then)
        {
            if (!IsVisible) base.Show();
            if (shown) { if (then != null) then(); return; }
            shown = true;
            var a = new DoubleAnimation(Hidden, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } };
            if (then != null) a.Completed += delegate { then(); };
            slide.BeginAnimation(TranslateTransform.YProperty, a);
        }

        void SlideOut(Action then)
        {
            if (!shown) { if (then != null) then(); return; }
            shown = false;
            var a = new DoubleAnimation(0, Hidden, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            if (then != null) a.Completed += delegate { then(); };
            slide.BeginAnimation(TranslateTransform.YProperty, a);
        }

        // Springy morph between sizes, like the real dynamic island.
        void Morph(double w, double h, bool opening, Action then)
        {
            IEasingFunction ease = opening
                ? (IEasingFunction)new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 7 }
                : new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.15 };
            var d = TimeSpan.FromMilliseconds(opening ? 560 : 320);
            var aw = new DoubleAnimation(pill.ActualWidth > 0 ? pill.ActualWidth : pill.Width, w, d) { EasingFunction = ease };
            var ah = new DoubleAnimation(pill.ActualHeight > 0 ? pill.ActualHeight : pill.Height, h, TimeSpan.FromMilliseconds(opening ? 480 : 300)) { EasingFunction = ease };
            if (then != null)
            {
                // continue a little before the spring settles, so it feels responsive
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(opening ? 300 : 300) };
                t.Tick += delegate { t.Stop(); then(); };
                t.Start();
            }
            pill.BeginAnimation(WidthProperty, aw);
            pill.BeginAnimation(HeightProperty, ah);
        }

        // Finish effect (replaces the wiggle): a gentle pop, a thin ring that ripples outward,
        // and the check mark drawing itself (or a green badge popping onto the app's logo).
        void Celebrate(Color accent, bool onLogo)
        {
            var popA = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(620) };
            popA.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
            popA.KeyFrames.Add(new EasingDoubleKeyFrame(1.045, KeyTime.FromPercent(0.22), new CubicEase { EasingMode = EasingMode.EaseOut }));
            popA.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 5 }));
            pop.BeginAnimation(ScaleTransform.ScaleXProperty, popA);
            pop.BeginAnimation(ScaleTransform.ScaleYProperty, popA);

            ripple.BorderBrush = new SolidColorBrush(accent);
            var dur = TimeSpan.FromMilliseconds(900);
            var grow = new DoubleAnimation(1, 1.16, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            rippleScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            rippleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.45, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, 0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });

            // (no glow: flat design)

            if (onLogo)
            {
                badge.Visibility = Visibility.Visible;
                var b = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(480)) { EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 4 } };
                badgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, b);
                badgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, b);
            }
            else if (check.Visibility == Visibility.Visible)
                check.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(420)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        // Don't sit on top of full-screen videos/games while idle.
        void CheckFullscreen()
        {
            if (busy || !resting || hwnd == IntPtr.Zero) return;
            bool fs = false;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != hwnd && fg != GetShellWindow() && fg != GetDesktopWindow())
                {
                    var cls = new System.Text.StringBuilder(64);
                    GetClassName(fg, cls, 64);
                    string c = cls.ToString();
                    if (c != "WorkerW" && c != "Progman")
                    {
                        RECT r; GetWindowRect(fg, out r);
                        var scr = System.Windows.Forms.Screen.FromHandle(fg).Bounds;
                        fs = !IsZoomed(fg) && r.L <= scr.Left && r.T <= scr.Top && r.R >= scr.Right && r.B >= scr.Bottom;
                    }
                }
            }
            catch { }
            if (fs != fullscreenHidden)
            {
                fullscreenHidden = fs;
                if (fs) SlideOut(null); else SlideIn(null);
            }
        }

        static Color Shade(Color c, double f) { return Color.FromArgb(c.A, (byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f)); }
        static Color Lighten(Color c, double f) { return Color.FromArgb(c.A, (byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f)); }

        static LinearGradientBrush Lin(double x1, double y1, double x2, double y2, params object[] stops)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) };
            for (int i = 0; i + 1 < stops.Length; i += 2) g.GradientStops.Add(new GradientStop((Color)stops[i], Convert.ToDouble(stops[i + 1])));
            return g;
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    }
}
