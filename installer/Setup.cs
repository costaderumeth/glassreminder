// Glass Reminders Setup & Uninstaller (by RUBEN)
// Single-file native WPF installer built with .NET Framework 4 (zero external dependencies).
// Supports interactive dark-mode UI + CLI flags:
//   --silent / /S           Unattended install or uninstall
//   --dir "<path>"          Custom install folder
//   --no-launch             Do not launch app after install
//   --no-desktop            Skip desktop shortcut
//   --no-startup            Skip Windows startup registration
//   --uninstall             Run in uninstall mode (also used by Windows Settings -> Apps)
//   --remove-data           In silent uninstall, also delete data.json & encrypted DPAPI data
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("Glass Reminders Setup")]
[assembly: AssemblyDescription("Installer for Glass Reminders by RUBEN")]
[assembly: AssemblyCompany("RUBEN")]
[assembly: AssemblyProduct("Glass Reminders")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace GlassRemindersSetup
{
    public static class Program
    {
        public const string AppName = "Glass Reminders";
        public const string ExeName = "Glass Reminders.exe";
        public const string Publisher = "RUBEN";
        public const string Version = "1.0.0";
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunName = "GlassReminders";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GlassReminders";
        public const string PayloadRes = "GlassReminders.payload.zip";

        [STAThread]
        public static int Main(string[] args)
        {
            bool uninstall = false, silent = false, noLaunch = false, noDesktop = false, noStartup = false, removeData = false;
            string customDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].Trim();
                string lo = a.ToLowerInvariant();
                if (lo == "--uninstall" || lo == "/u" || lo == "/uninstall") uninstall = true;
                else if (lo == "--silent" || lo == "/s" || lo == "/quiet" || lo == "/qn") silent = true;
                else if (lo == "--no-launch") noLaunch = true;
                else if (lo == "--no-desktop") noDesktop = true;
                else if (lo == "--no-startup") noStartup = true;
                else if (lo == "--remove-data") removeData = true;
                else if ((lo == "--dir" || lo == "/d") && i + 1 < args.Length) { customDir = args[++i]; }
            }

            if (silent)
            {
                try
                {
                    if (uninstall)
                    {
                        string dir = customDir ?? InstallerCore.DetectInstalledDir();
                        InstallerCore.Uninstall(dir, removeData, delegate { });
                    }
                    else
                    {
                        string dir = customDir ?? InstallerCore.DefaultDir();
                        InstallerCore.Install(dir, !noDesktop, true, !noStartup, !noLaunch, delegate { });
                    }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            var app = new Application();
            app.Run(new SetupWindow(uninstall, customDir));
            return 0;
        }
    }

    static class InstallerCore
    {
        public static string DefaultDir()
        {
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", Program.AppName);
        }

        public static string DetectInstalledDir()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Program.UninstallKey))
                {
                    if (k != null)
                    {
                        var loc = k.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc)) return loc;
                    }
                }
            }
            catch { }
            string selfDir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrEmpty(selfDir) && File.Exists(System.IO.Path.Combine(selfDir, Program.ExeName)))
                return selfDir;
            return DefaultDir();
        }

        public static void StopRunningApp()
        {
            try
            {
                var procs = Process.GetProcessesByName("Glass Reminders");
                foreach (var p in procs)
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.CloseMainWindow();
                            if (!p.WaitForExit(1500)) p.Kill();
                            p.WaitForExit(2000);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string args, string description)
        {
            string dir = System.IO.Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { targetPath });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { workingDir });
            if (!string.IsNullOrEmpty(args))
                lt.InvokeMember("Arguments", BindingFlags.SetProperty, null, lnk, new object[] { args });
            lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { targetPath + ",0" });
            if (!string.IsNullOrEmpty(description))
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { description });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
        }

        public static void Install(string installDir, bool desktopShortcut, bool startMenuShortcut, bool startWithWindows, bool launchAfter, Action<int, string> progress)
        {
            progress(10, "Closing any running instance...");
            StopRunningApp();

            progress(25, "Creating install folder...");
            Directory.CreateDirectory(installDir);

            progress(45, "Extracting Glass Reminders files...");
            long totalBytes = 0;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Program.PayloadRes))
            {
                if (stream == null) throw new InvalidOperationException("Embedded installer payload is missing.");
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string rel = entry.FullName.Replace('/', '\\').TrimStart('\\');
                        string dest = System.IO.Path.Combine(installDir, rel);
                        string parent = System.IO.Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        using (var es = entry.Open())
                        using (var fs = File.Create(dest))
                        {
                            es.CopyTo(fs);
                        }
                        totalBytes += entry.Length;
                    }
                }
            }

            progress(65, "Saving uninstaller...");
            string selfExe = Assembly.GetExecutingAssembly().Location;
            string uninstExe = System.IO.Path.Combine(installDir, "Uninstall.exe");
            if (!string.Equals(System.IO.Path.GetFullPath(selfExe), System.IO.Path.GetFullPath(uninstExe), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selfExe, uninstExe, true);
            }
            string exePath = System.IO.Path.Combine(installDir, Program.ExeName);

            progress(78, "Creating shortcuts...");
            if (desktopShortcut)
            {
                string deskLnk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Program.AppName + ".lnk");
                CreateShortcut(deskLnk, exePath, installDir, null, "Glass Reminders by RUBEN");
            }
            if (startMenuShortcut)
            {
                string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.AppName);
                CreateShortcut(System.IO.Path.Combine(smDir, Program.AppName + ".lnk"), exePath, installDir, null, "Glass Reminders by RUBEN");
                CreateShortcut(System.IO.Path.Combine(smDir, "Uninstall " + Program.AppName + ".lnk"), uninstExe, installDir, "--uninstall", "Uninstall Glass Reminders");
            }

            progress(88, "Updating Windows settings...");
            using (var rk = Registry.CurrentUser.CreateSubKey(Program.RunKey))
            {
                if (rk != null)
                {
                    if (startWithWindows) rk.SetValue(Program.RunName, "\"" + exePath + "\"");
                    else if (rk.GetValue(Program.RunName) != null) rk.DeleteValue(Program.RunName, false);
                }
            }

            using (var uk = Registry.CurrentUser.CreateSubKey(Program.UninstallKey))
            {
                if (uk != null)
                {
                    uk.SetValue("DisplayName", Program.AppName);
                    uk.SetValue("Publisher", Program.Publisher);
                    uk.SetValue("DisplayVersion", Program.Version);
                    uk.SetValue("DisplayIcon", exePath + ",0");
                    uk.SetValue("InstallLocation", installDir);
                    uk.SetValue("UninstallString", "\"" + uninstExe + "\" --uninstall");
                    uk.SetValue("QuietUninstallString", "\"" + uninstExe + "\" --uninstall --silent");
                    uk.SetValue("EstimatedSize", (int)Math.Max(256, (totalBytes + 200000) / 1024), RegistryValueKind.DWord);
                    uk.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    uk.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }

            progress(100, "Installed successfully!");
            if (launchAfter && File.Exists(exePath))
            {
                Process.Start(new ProcessStartInfo { FileName = exePath, WorkingDirectory = installDir, UseShellExecute = true });
            }
        }

        public static void Uninstall(string installDir, bool removeUserData, Action<int, string> progress)
        {
            progress(15, "Stopping Glass Reminders...");
            StopRunningApp();

            progress(35, "Removing shortcuts and startup entry...");
            try
            {
                string deskLnk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Program.AppName + ".lnk");
                if (File.Exists(deskLnk)) File.Delete(deskLnk);
            }
            catch { }

            try
            {
                string smDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Program.AppName);
                if (Directory.Exists(smDir)) Directory.Delete(smDir, true);
            }
            catch { }

            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(Program.RunKey, true))
                {
                    if (rk != null && rk.GetValue(Program.RunName) != null) rk.DeleteValue(Program.RunName, false);
                }
            }
            catch { }

            try { Registry.CurrentUser.DeleteSubKeyTree(Program.UninstallKey, false); } catch { }

            progress(65, "Removing application files...");
            if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
            {
                TryDeleteFile(System.IO.Path.Combine(installDir, Program.ExeName));
                TryDeleteFile(System.IO.Path.Combine(installDir, "README.md"));
                TryDeleteDir(System.IO.Path.Combine(installDir, "integrations"));
                if (removeUserData)
                {
                    TryDeleteFile(System.IO.Path.Combine(installDir, "data.json"));
                }
            }

            if (removeUserData)
            {
                progress(82, "Removing saved clipboard and encrypted settings...");
                string appDataDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlassReminders");
                TryDeleteDir(appDataDir);
            }

            progress(100, "Glass Reminders has been uninstalled.");

            // Schedule cleanup of Uninstall.exe (and folder if empty) after this process exits
            if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
            {
                string uninstExe = System.IO.Path.Combine(installDir, "Uninstall.exe");
                string cmdArgs = removeUserData
                    ? string.Format("/c ping 127.0.0.1 -n 3 > nul & del /f /q \"{0}\" 2>nul & rmdir /s /q \"{1}\" 2>nul", uninstExe, installDir)
                    : string.Format("/c ping 127.0.0.1 -n 3 > nul & del /f /q \"{0}\" 2>nul & rmdir \"{1}\" 2>nul", uninstExe, installDir);
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = cmdArgs,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                }
                catch { }
            }
        }

        static void TryDeleteFile(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
        static void TryDeleteDir(string p) { try { if (Directory.Exists(p)) Directory.Delete(p, true); } catch { } }
    }

    public class SetupWindow : Window
    {
        static readonly Brush Bg = Br("#FF0A0A0C");
        static readonly Brush Card = Br("#FF141418");
        static readonly Brush Stroke = Br("#FF26262E");
        static readonly Brush Accent = Br("#FF8B5CF6");
        static readonly Brush Green = Br("#FF22C55E");
        static readonly Brush Red = Br("#FFEF4444");
        static readonly Brush TextHi = Br("#FFF4F4F5");
        static readonly Brush TextMid = Br("#FFA1A1AA");
        static readonly Brush TextLo = Br("#FF71717A");

        readonly bool uninstallMode;
        TextBox dirBox;
        CheckBox chkDesktop, chkStartMenu, chkStartup, chkLaunch, chkRemoveData;
        Border progressTrack, progressFill;
        TextBlock statusText;
        Button primaryBtn, cancelBtn, browseBtn;
        bool busy, finished;

        public SetupWindow(bool uninstall, string customDir)
        {
            uninstallMode = uninstall;
            Title = uninstall ? "Uninstall Glass Reminders" : "Glass Reminders Setup";
            Width = 540;
            Height = uninstall ? 380 : 540;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Foreground = TextHi;

            Content = BuildUI(customDir);
        }

        UIElement BuildUI(string customDir)
        {
            var outer = new Border
            {
                Margin = new Thickness(16),
                CornerRadius = new CornerRadius(24),
                Background = Bg,
                BorderBrush = Stroke,
                BorderThickness = new Thickness(1.2),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Direction = 270, Opacity = 0.55, Color = Colors.Black }
            };

            var root = new Grid { Margin = new Thickness(26, 22, 26, 22) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // body
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // progress
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // buttons

            // Header (draggable)
            var hdr = new Grid { Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.ColumnDefinitions.Add(new ColumnDefinition());
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.MouseLeftButtonDown += (s, e) => { if (!(e.OriginalSource is Button)) { try { DragMove(); } catch { } } };

            var iconGrid = new Grid { Width = 46, Height = 46, Margin = new Thickness(0, 0, 14, 0) };
            iconGrid.Children.Add(new Ellipse
            {
                Fill = new LinearGradientBrush(Color.FromRgb(139, 92, 246), Color.FromRgb(236, 72, 153), 45)
            });
            iconGrid.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M14,24 L21,31 L33,17"),
                Stroke = Brushes.White,
                StrokeThickness = 3.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
            hdr.Children.Add(iconGrid);

            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock
            {
                Text = uninstallMode ? "Uninstall Glass Reminders" : "Glass Reminders",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextHi,
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI")
            });
            titles.Children.Add(new TextBlock
            {
                Text = uninstallMode ? "Remove Glass Reminders from this PC" : "Version " + Program.Version + " · by " + Program.Publisher + " · Free & Private",
                FontSize = 12.5,
                Foreground = TextMid,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(titles, 1);
            hdr.Children.Add(titles);

            var closeBtn = MakeFlatBtn("✕", 34, 34, Card, TextMid);
            closeBtn.Click += delegate { if (!busy) Close(); };
            Grid.SetColumn(closeBtn, 2);
            hdr.Children.Add(closeBtn);
            root.Children.Add(hdr);

            // Body
            var body = new StackPanel { Margin = new Thickness(0, 20, 0, 12) };
            if (uninstallMode)
            {
                string foundDir = customDir ?? InstallerCore.DetectInstalledDir();
                body.Children.Add(InfoCard("Installed folder", foundDir));
                chkRemoveData = OptionCheck("Also delete saved subscriptions, to-dos & encrypted clipboard history", false);
                body.Children.Add(chkRemoveData);
                dirBox = new TextBox { Text = foundDir, Visibility = Visibility.Collapsed };
                body.Children.Add(dirBox);
            }
            else
            {
                body.Children.Add(new TextBlock
                {
                    Text = "Subscriptions, to-do list, offline clipboard letter formatter, colourful settings and a sleek Dynamic Island — encrypted locally on your PC.",
                    FontSize = 13,
                    Foreground = TextMid,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 16)
                });

                body.Children.Add(new TextBlock
                {
                    Text = "INSTALL LOCATION",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextLo,
                    Margin = new Thickness(2, 0, 0, 6)
                });

                var dirRow = new Grid { Margin = new Thickness(0, 0, 0, 14) };
                dirRow.ColumnDefinitions.Add(new ColumnDefinition());
                dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                dirBox = new TextBox
                {
                    Text = customDir ?? InstallerCore.DefaultDir(),
                    Background = Card,
                    Foreground = TextHi,
                    BorderBrush = Stroke,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    FontSize = 12.5,
                    CaretBrush = Brushes.White
                };
                browseBtn = MakeFlatBtn("Browse…", 84, 34, Card, TextHi);
                browseBtn.Margin = new Thickness(8, 0, 0, 0);
                browseBtn.Click += delegate
                {
                    using (var dlg = new WF.FolderBrowserDialog { Description = "Choose where to install Glass Reminders", SelectedPath = dirBox.Text })
                    {
                        if (dlg.ShowDialog() == WF.DialogResult.OK)
                        {
                            string sel = dlg.SelectedPath;
                            if (!sel.EndsWith(Program.AppName, StringComparison.OrdinalIgnoreCase))
                                sel = System.IO.Path.Combine(sel, Program.AppName);
                            dirBox.Text = sel;
                        }
                    }
                };
                Grid.SetColumn(browseBtn, 1);
                dirRow.Children.Add(dirBox);
                dirRow.Children.Add(browseBtn);
                body.Children.Add(dirRow);

                var optsCard = new Border { CornerRadius = new CornerRadius(14), Background = Card, BorderBrush = Stroke, BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 8) };
                var opts = new StackPanel();
                chkDesktop = OptionCheck("Create Desktop shortcut", true);
                chkStartMenu = OptionCheck("Add to Start Menu", true);
                chkStartup = OptionCheck("Start Glass Reminders with Windows", true);
                chkLaunch = OptionCheck("Launch Glass Reminders when setup finishes", true);
                opts.Children.Add(chkDesktop);
                opts.Children.Add(chkStartMenu);
                opts.Children.Add(chkStartup);
                opts.Children.Add(chkLaunch);
                optsCard.Child = opts;
                body.Children.Add(optsCard);
            }
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            // Progress bar & status
            var progPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 16) };
            statusText = new TextBlock
            {
                Text = uninstallMode ? "Ready to uninstall." : "No admin rights needed · Per-user install",
                FontSize = 12,
                Foreground = TextMid,
                Margin = new Thickness(2, 0, 0, 8)
            };
            progressTrack = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = Br("#FF1D1D24"), ClipToBounds = true };
            progressFill = new Border { Height = 8, Width = 0, CornerRadius = new CornerRadius(4), Background = uninstallMode ? Red : Accent, HorizontalAlignment = HorizontalAlignment.Left };
            progressTrack.Child = progressFill;
            progPanel.Children.Add(statusText);
            progPanel.Children.Add(progressTrack);
            Grid.SetRow(progPanel, 2);
            root.Children.Add(progPanel);

            // Footer buttons
            var btns = new Grid();
            btns.ColumnDefinitions.Add(new ColumnDefinition());
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btns.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            cancelBtn = MakeFlatBtn("Cancel", 96, 40, Card, TextMid);
            cancelBtn.Click += delegate { if (!busy) Close(); };
            Grid.SetColumn(cancelBtn, 1);

            primaryBtn = MakeFlatBtn(uninstallMode ? "Uninstall" : "Install Now", 142, 40, uninstallMode ? Red : Accent, Brushes.White);
            primaryBtn.FontWeight = FontWeights.SemiBold;
            primaryBtn.Margin = new Thickness(10, 0, 0, 0);
            primaryBtn.Click += OnPrimaryClick;
            Grid.SetColumn(primaryBtn, 2);

            btns.Children.Add(cancelBtn);
            btns.Children.Add(primaryBtn);
            Grid.SetRow(btns, 3);
            root.Children.Add(btns);

            outer.Child = root;
            return outer;
        }

        void OnPrimaryClick(object sender, RoutedEventArgs e)
        {
            if (finished) { Close(); return; }
            if (busy) return;
            busy = true;
            primaryBtn.IsEnabled = false;
            cancelBtn.IsEnabled = false;
            if (browseBtn != null) browseBtn.IsEnabled = false;

            string targetDir = dirBox.Text.Trim();
            bool desk = chkDesktop != null && chkDesktop.IsChecked == true;
            bool sm = chkStartMenu != null && chkStartMenu.IsChecked == true;
            bool start = chkStartup != null && chkStartup.IsChecked == true;
            bool launch = chkLaunch != null && chkLaunch.IsChecked == true;
            bool delData = chkRemoveData != null && chkRemoveData.IsChecked == true;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    Action<int, string> report = (pct, msg) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        statusText.Text = msg;
                        double w = progressTrack.ActualWidth > 0 ? progressTrack.ActualWidth : 450;
                        progressFill.Width = w * (pct / 100.0);
                    }));

                    if (uninstallMode) InstallerCore.Uninstall(targetDir, delData, report);
                    else InstallerCore.Install(targetDir, desk, sm, start, launch, report);

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        busy = false;
                        finished = true;
                        progressFill.Background = Green;
                        primaryBtn.Background = Green;
                        primaryBtn.Content = "Finish";
                        primaryBtn.IsEnabled = true;
                        cancelBtn.Visibility = Visibility.Collapsed;
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        busy = false;
                        statusText.Text = "Error: " + ex.Message;
                        statusText.Foreground = Red;
                        primaryBtn.IsEnabled = true;
                        cancelBtn.IsEnabled = true;
                        if (browseBtn != null) browseBtn.IsEnabled = true;
                    }));
                }
            });
        }

        static UIElement InfoCard(string label, string val)
        {
            var b = new Border { CornerRadius = new CornerRadius(12), Background = Card, BorderBrush = Stroke, BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 14) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = TextLo });
            sp.Children.Add(new TextBlock { Text = val, FontSize = 12.5, Foreground = TextHi, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            b.Child = sp;
            return b;
        }

        static CheckBox OptionCheck(string label, bool isChecked)
        {
            return new CheckBox
            {
                Content = new TextBlock { Text = label, Foreground = TextHi, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 0) },
                IsChecked = isChecked,
                Margin = new Thickness(0, 0, 0, 10),
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
        }

        static Button MakeFlatBtn(string text, double w, double h, Brush bg, Brush fg)
        {
            var btn = new Button
            {
                Content = text,
                Width = w,
                Height = h,
                Background = bg,
                Foreground = fg,
                BorderThickness = new Thickness(0),
                FontSize = 13,
                Cursor = Cursors.Hand
            };
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            btn.Template = tpl;
            return btn;
        }

        static Brush Br(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }
}
