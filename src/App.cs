using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("倒握鼠标")]
[assembly: AssemblyProduct("倒握鼠标")]
[assembly: AssemblyDescription("校正鼠标旋转 180° 后的指针、按键和滚轮方向")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace FlipMouse
{
    internal sealed class App : IDisposable
    {
        private const string SessionEvent = @"Local\FlipMouse.Show.263FDC98-97DD-4E21-B0D5-B525F033E3C2";
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FlipMouse", "options.txt");

        internal readonly Window Window;
        private MouseEngine engine;
        private CursorBadge badge;
        private SystemButtons systemButtons;
        private int speed = 100, badgeMode;
        private Snapshot current;
        private static readonly int[] Speeds = { 75, 100, 110, 125, 150, 175 };
        private static readonly string TuningPath = Path.Combine(Path.GetDirectoryName(SettingsPath), "tuning.txt");
        private Forms.NotifyIcon tray;
        private Forms.ContextMenu menu;
        private Forms.MenuItem toggleItem;
        private Drawing.Icon activeIcon, pausedIcon;
        private RegisteredWaitHandle showListener;
        private Options saved;
        private bool disposed;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--restore-on-exit") return SystemButtons.Guard(args);
            try
            {
                bool first;
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, SessionEvent, out first))
                {
                    if (!first) { show.Set(); return 0; }
                    var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    using (var app = new App())
                    {
                        app.Connect(show, args.Length == 1 && args[0] == "--window-test");
                        return application.Run(app.Window);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("倒握鼠标未能继续运行。\n" + ex.GetBaseException().Message,
                                "倒握鼠标", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
        }

        private static Stream Resource(string file)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(file);
        }

        internal App()
        {
            using (var source = Resource("Main.xaml"))
                Window = (Window)XamlReader.Load(source);
            using (var icon = Resource("active.ico"))
                Window.Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            Find<Button>("Toggle").Click += delegate
            {
                engine.Post(Command.Toggle);
                if (Mouse.LeftButton == MouseButtonState.Released && Find<Button>("Toggle").IsMouseOver)
                    Keyboard.ClearFocus();
            };
            Find<CheckBox>("Swap").Click += delegate { engine.Post(Command.Swap); };
            Find<CheckBox>("Scroll").Click += delegate { engine.Post(Command.Scroll); };
            Find<CheckBox>("Keys").Click += delegate { engine.Post(Command.Keys); };
            int leftClicks = 0, rightClicks = 0;
            var testArea = Find<Border>("ClickPad");
            testArea.PreviewMouseDown += delegate(object sender, MouseButtonEventArgs args)
            {
                if (args.ChangedButton != MouseButton.Left && args.ChangedButton != MouseButton.Right) return;
                bool left = args.ChangedButton == MouseButton.Left;
                if (left) leftClicks++; else rightClicks++;
                var l = Find<TextBlock>("LeftCount");
                var r = Find<TextBlock>("RightCount");
                l.Text = "左键  " + leftClicks;
                r.Text = "右键  " + rightClicks;
                l.Foreground = left ? Brushes.Teal : Brushes.SlateGray;
                r.Foreground = left ? Brushes.SlateGray : Brushes.Teal;
                args.Handled = true;
            };
            Window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Escape && !Find<ComboBox>("Speed").IsDropDownOpen &&
                    !Find<ComboBox>("BadgeMode").IsDropDownOpen)
                {
                    args.Handled = true;
                    engine.Post(Command.Pause);
                }
            };
            Window.StateChanged += delegate
            {
                if (Window.WindowState == WindowState.Minimized) Window.Hide();
            };
            Window.Closed += delegate { Dispose(); };
        }

        private T Find<T>(string name) where T : class
        {
            return (T)Window.FindName(name);
        }

        private static Drawing.Icon LoadIcon(string name)
        {
            using (Stream input = Resource(name))
            using (var icon = new Drawing.Icon(input, Forms.SystemInformation.SmallIconSize))
                return (Drawing.Icon)icon.Clone();
        }

        private static Options LoadOptions()
        {
            try
            {
                int value;
                if (File.Exists(SettingsPath) && Int32.TryParse(File.ReadAllText(SettingsPath), out value)
                    && value >= 0 && value <= 7) return (Options)value;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Options.Swap | Options.Scroll;
        }

        private void SaveOptions(Snapshot state)
        {
            if (state.Options == saved) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, ((int)state.Options).ToString());
                saved = state.Options;
            }
            catch (Exception)
            {
                if (state.Warning == null) state.Warning = "选项已生效，但无法保存到本机。";
            }
        }

        private void SetupTuning()
        {
            try
            {
                if (File.Exists(TuningPath))
                {
                    string[] items = File.ReadAllText(TuningPath).Trim().Split(' ');
                    int value;
                    if (items.Length == 2 && Int32.TryParse(items[0], out value) && Array.IndexOf(Speeds, value) >= 0)
                        speed = value;
                    if (items.Length == 2 && Int32.TryParse(items[1], out value) && value >= 0 && value <= 2)
                        badgeMode = value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var speedBox = Find<ComboBox>("Speed");
            var modeBox = Find<ComboBox>("BadgeMode");
            speedBox.SelectedIndex = Array.IndexOf(Speeds, speed);
            modeBox.SelectedIndex = badgeMode;
            badge.SetMode(badgeMode);
            speedBox.SelectionChanged += delegate
            {
                if (speedBox.SelectedIndex < 0 || engine == null) return;
                speed = Speeds[speedBox.SelectedIndex];
                engine.ChangeSpeed(speed);
                SaveTuning();
            };
            modeBox.SelectionChanged += delegate
            {
                if (modeBox.SelectedIndex < 0) return;
                badgeMode = modeBox.SelectedIndex;
                badge.SetMode(badgeMode);
                if (current != null) Paint(current);
                SaveTuning();
            };
        }

        private void SaveTuning()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TuningPath));
                File.WriteAllText(TuningPath, speed + " " + badgeMode);
            }
            catch (Exception)
            {
                Find<TextBlock>("Warning").Text = "选项已生效，但无法保存到本机。";
                Find<Border>("Alert").Visibility = Visibility.Visible;
            }
        }

        private void Connect(EventWaitHandle show, bool windowTest)
        {
            activeIcon = LoadIcon("active.ico");
            pausedIcon = LoadIcon("paused.ico");
            badge = new CursorBadge();
            SetupTuning();
            if (!windowTest) systemButtons = new SystemButtons();
            toggleItem = new Forms.MenuItem("暂停倒握", delegate { engine.Post(Command.Toggle); });
            menu = new Forms.ContextMenu(new[] {
                new Forms.MenuItem("打开倒握鼠标", delegate { Show(); }) { DefaultItem = true },
                toggleItem,
                new Forms.MenuItem("-"),
                new Forms.MenuItem("退出并恢复鼠标", delegate { Window.Close(); })
            });
            tray = new Forms.NotifyIcon { Icon = pausedIcon, Text = "倒握鼠标", ContextMenu = menu, Visible = true };
            tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left) Show();
            };
            showListener = ThreadPool.RegisterWaitForSingleObject(show,
                delegate { Window.Dispatcher.BeginInvoke(new Action(Show)); }, null, Timeout.Infinite, false);
            saved = LoadOptions();
            engine = new MouseEngine(saved, state => Window.Dispatcher.BeginInvoke(
                new Action(() => Update(state))), new Native(),
                systemButtons == null ? null : new ButtonSwap(systemButtons), badge.OnMovement, speed);
            engine.Start();
        }

        private void Show()
        {
            if (disposed) return;
            Window.Show();
            Window.WindowState = WindowState.Normal;
            Window.Activate();
        }

        private void Update(Snapshot state)
        {
            if (disposed) return;
            current = state;
            badge.SetActive(state.Active);
            if (state.Active && badgeMode != 2 && !badge.Available)
            {
                state.Detail = "方向已校正，绿点暂不可用";
                if (state.Warning == null) state.Warning = "光标标记暂时不可用，方向校正仍在运行。";
            }
            SaveOptions(state);
            Paint(state);
            tray.Icon = state.Active ? activeIcon : pausedIcon;
            toggleItem.Text = state.Active || state.Recovering ? "暂停倒握" : "开启倒握";
            tray.Text = "倒握鼠标 · " + (state.Active ? "已开启" : state.Recovering ? "恢复中" : "已暂停") +
                (state.Shortcut == null ? "" : "  " + state.Shortcut);
            if (state.Warning != null && !Window.IsVisible)
                tray.ShowBalloonTip(3500, "倒握鼠标", state.Warning, Forms.ToolTipIcon.Warning);
        }

        internal void Paint(Snapshot state)
        {
            bool on = state.Active || state.Recovering;
            Find<TextBlock>("Status").Text = state.Recovering ? "正在恢复倒握" : on ? "倒握已开启" : "倒握已暂停";
            string hint = badgeMode == 0 ? "尾部朝前，停稳后显示绿点" :
                          badgeMode == 1 ? "尾部朝前，绿点跟随光标" : "鼠标尾部朝前，绿点已关闭";
            Find<TextBlock>("Instruction").Text = state.Recovering ? "正在重试校正鼠标方向" :
                state.Detail ?? (on ? hint : "鼠标已恢复正常，按键朝前");
            Find<TextBlock>("ActionLabel").Text = on ? "暂停倒握" : "开启倒握";
            Find<System.Windows.Shapes.Path>("ActionIcon").Data = Geometry.Parse(
                on ? "M0,0 H4 V12 H0 Z M7,0 H11 V12 H7 Z" : "M1,0 L12,6 L1,12 Z");
            Find<Border>("Hero").Background = (Brush)Window.Resources[on ? "Teal" : "Slate"];
            Find<System.Windows.Shapes.Ellipse>("Dot").Fill = state.Recovering ? Brushes.Orange :
                on ? new SolidColorBrush(Color.FromRgb(0, 217, 163)) : Brushes.LightGray;
            Find<Canvas>("MouseArt").RenderTransform = new RotateTransform(on ? 0 : 180);
            Find<CheckBox>("Swap").IsChecked = (state.Options & Options.Swap) != 0;
            Find<CheckBox>("Scroll").IsChecked = (state.Options & Options.Scroll) != 0;
            Find<CheckBox>("Keys").IsChecked = (state.Options & Options.Keys) != 0;
            Find<StackPanel>("Shortcut").Visibility = state.Shortcut == null ? Visibility.Hidden : Visibility.Visible;
            if (state.Shortcut != null)
            {
                string[] keys = state.Shortcut.Split('+');
                Find<TextBlock>("Mod").Text = keys[1].Trim();
                Find<TextBlock>("Hotkey").Text = keys[2].Trim();
            }
            Find<Border>("Alert").Visibility = state.Warning == null ? Visibility.Collapsed : Visibility.Visible;
            Find<TextBlock>("Warning").Text = state.Warning ?? "";
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (engine != null) engine.Dispose();
            if (systemButtons != null) systemButtons.Dispose();
            if (badge != null) badge.Dispose();
            if (showListener != null) showListener.Unregister(null);
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (menu != null) menu.Dispose();
            if (activeIcon != null) activeIcon.Dispose();
            if (pausedIcon != null) pausedIcon.Dispose();
        }
    }
}
