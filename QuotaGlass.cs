using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaPoint = System.Windows.Point;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace QuotaGlass
{
    public class QuotaWindowItem
    {
        public string ProviderId;
        public string WindowId;
        public string Label;
        public double UsedPct;
        public DateTime? ResetsAtUtc;
        public bool IsStale;

        public double RemainingPct
        {
            get
            {
                double r = 100.0 - UsedPct;
                if (r < 0.0) return 0.0;
                if (r > 100.0) return 100.0;
                return r;
            }
        }
    }

    public class ProviderGroup
    {
        public string ProviderId;
        public string DisplayTitle;
        public bool IsStale;
        public DateTime? FetchedAtUtc;
        public List<QuotaWindowItem> Items = new List<QuotaWindowItem>();
    }

    public class AppSettings
    {
        public double Left = double.NaN;
        public double Top = double.NaN;
        public bool Collapsed = false;
        public bool Topmost = true;
    }

    public static class NativeMethods
    {
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        public const int DWMWCP_ROUND = 2;
        public const int DWMSBT_TRANSIENTWINDOW = 3; // Win11 Acrylic

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr handle);
    }

    public class MainWindow : Window
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunRegistryValue = "QuotaGlass";
        private const double CardWidth = 278.0;

        private readonly string _cachePath;
        private readonly string _liveCachePath;
        private readonly string _codexSessionsDir;
        private readonly string _settingsDir;
        private readonly string _settingsPath;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        private AppSettings _settings = new AppSettings();
        private List<ProviderGroup> _groups = new List<ProviderGroup>();
        private DateTime? _latestFetchUtc = null;
        private bool _isRefreshing = false;
        private bool _isCodexRefreshing = false;
        private bool _isExiting = false;

        // UI elements
        private Grid _rootGrid;
        private Border _cardContainer;
        private Border _pillContainer;
        private StackPanel _sectionsPanel;
        private StackPanel _pillItemsPanel;
        private Ellipse _headerDot;
        private Ellipse _pillDot;
        private TextBlock _headerTitle;
        private TextBlock _syncStatusText;
        private System.Windows.Shapes.Path _refreshIconPath;
        private RotateTransform _refreshRotate;
        private System.Windows.Shapes.Path _pinIconPath;

        // Watchers & Timers
        private FileSystemWatcher _watcher;
        private List<FileSystemWatcher> _codexWatchers = new List<FileSystemWatcher>();
        private DispatcherTimer _debounceTimer;
        private DispatcherTimer _tickTimer;
        private DispatcherTimer _autoRefreshTimer;

        // Tray
        private Forms.NotifyIcon _trayIcon;
        private IntPtr _trayHIcon = IntPtr.Zero;
        private Forms.ToolStripMenuItem _trayCollapseItem;
        private Forms.ToolStripMenuItem _trayTopmostItem;
        private Forms.ToolStripMenuItem _trayAutostartItem;

        // Context menu items
        private MenuItem _ctxCollapseItem;
        private MenuItem _ctxTopmostItem;
        private MenuItem _ctxAutostartItem;

        private static readonly MediaFontFamily UiFont = new MediaFontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

        public MainWindow()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _cachePath = System.IO.Path.Combine(home, ".usage-float", "usage-cache.json");
            _codexSessionsDir = System.IO.Path.Combine(home, ".codex", "sessions");
            _settingsDir = System.IO.Path.Combine(home, ".quota-glass");
            _settingsPath = System.IO.Path.Combine(_settingsDir, "settings.json");
            _liveCachePath = System.IO.Path.Combine(_settingsDir, "live-cache.json");
            _json.MaxJsonLength = 16 * 1024 * 1024;

            LoadSettings();
            ConfigureWindow();
            BuildUi();
            BuildContextMenu();
            SetupTrayIcon();
            SetupTimersAndWatcher();

            Loaded += OnWindowLoaded;
            Closing += OnWindowClosing;
            KeyDown += OnWindowKeyDown;
        }

        private void ConfigureWindow()
        {
            Title = "QuotaGlass";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = false;
            Background = System.Windows.Media.Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = _settings.Topmost;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            WindowChrome chrome = new WindowChrome();
            chrome.GlassFrameThickness = new Thickness(-1);
            chrome.CaptionHeight = 0;
            chrome.ResizeBorderThickness = new Thickness(0);
            chrome.CornerRadius = new CornerRadius(0);
            WindowChrome.SetWindowChrome(this, chrome);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int dark = 1;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int corner = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

                int backdrop = NativeMethods.DWMSBT_TRANSIENTWINDOW;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

                // Subtle dark hairline border in COLORREF (0x00BBGGRR)
                int borderColor = 0x003D3735;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

                int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
                NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TOOLWINDOW);
            }
        }

        private void BuildUi()
        {
            _rootGrid = new Grid();

            // Dark translucent frosted veil over Win11 Acrylic backdrop
            LinearGradientBrush glassVeil = new LinearGradientBrush();
            glassVeil.StartPoint = new MediaPoint(0, 0);
            glassVeil.EndPoint = new MediaPoint(0, 1);
            glassVeil.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x94, 0x15, 0x17, 0x1F), 0.0));
            glassVeil.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0xB4, 0x0B, 0x0C, 0x11), 1.0));
            _rootGrid.Background = glassVeil;

            // Subtle Apple/Raycast top glass edge sheen
            Border topSheen = new Border();
            topSheen.Height = 1;
            topSheen.VerticalAlignment = VerticalAlignment.Top;
            topSheen.IsHitTestVisible = false;
            LinearGradientBrush sheenBrush = new LinearGradientBrush();
            sheenBrush.StartPoint = new MediaPoint(0, 0.5);
            sheenBrush.EndPoint = new MediaPoint(1, 0.5);
            sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0));
            sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), 0.5));
            sheenBrush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
            topSheen.Background = sheenBrush;

            // Build Compact Card view
            _cardContainer = BuildCardView();
            // Build Collapsed Pill view
            _pillContainer = BuildPillView();

            _rootGrid.Children.Add(_cardContainer);
            _rootGrid.Children.Add(_pillContainer);
            _rootGrid.Children.Add(topSheen);

            _rootGrid.MouseLeftButtonDown += OnRootMouseLeftButtonDown;

            Content = _rootGrid;
            ApplyCollapsedVisualState(false);
        }

        private Border BuildCardView()
        {
            Border card = new Border();
            card.Width = CardWidth;
            card.Padding = new Thickness(15, 11, 15, 13);

            StackPanel outer = new StackPanel();
            outer.Orientation = Orientation.Vertical;

            // Header bar
            Grid header = new Grid();
            header.Margin = new Thickness(0, 0, 0, 8);
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel titleLeft = new StackPanel();
            titleLeft.Orientation = Orientation.Horizontal;
            titleLeft.VerticalAlignment = VerticalAlignment.Center;

            _headerDot = CreateStatusDot();
            titleLeft.Children.Add(_headerDot);

            _headerTitle = new TextBlock();
            _headerTitle.Text = "额度余量";
            _headerTitle.FontFamily = UiFont;
            _headerTitle.FontSize = 12.5;
            _headerTitle.FontWeight = FontWeights.SemiBold;
            _headerTitle.Foreground = BrushFromHex(0xF3, 0xF5, 0xF9);
            _headerTitle.Margin = new Thickness(7, 0, 6, 0);
            _headerTitle.VerticalAlignment = VerticalAlignment.Center;
            titleLeft.Children.Add(_headerTitle);

            _syncStatusText = new TextBlock();
            _syncStatusText.Text = "读取中";
            _syncStatusText.FontFamily = UiFont;
            _syncStatusText.FontSize = 10.0;
            _syncStatusText.Foreground = BrushFromHex(0x76, 0x7F, 0x94);
            _syncStatusText.VerticalAlignment = VerticalAlignment.Center;
            _syncStatusText.Margin = new Thickness(0, 1, 0, 0);
            titleLeft.Children.Add(_syncStatusText);

            Grid.SetColumn(titleLeft, 0);
            header.Children.Add(titleLeft);

            // Right action icons
            StackPanel actions = new StackPanel();
            actions.Orientation = Orientation.Horizontal;
            actions.VerticalAlignment = VerticalAlignment.Center;

            // Refresh icon button
            _refreshRotate = new RotateTransform(0, 6, 6);
            _refreshIconPath = CreateSvgPath("M 10.5 6 A 4.5 4.5 0 1 1 9.1 2.75 M 9.5 1.2 L 9.5 3.6 L 7.1 3.6", 1.35);
            _refreshIconPath.RenderTransform = _refreshRotate;
            Border refreshBtn = CreateIconButton(_refreshIconPath, "立即刷新额度 (F5)", delegate { TriggerRefreshAsync(); });
            actions.Children.Add(refreshBtn);

            // Pin icon button
            _pinIconPath = CreateSvgPath("M 4.5 2 L 8.5 2 L 8.5 5.2 L 10 6.8 L 10 7.8 L 6.9 7.8 L 6.9 11 L 6.1 11 L 6.1 7.8 L 3 7.8 L 3 6.8 L 4.5 5.2 Z", 1.2);
            UpdatePinIconVisual();
            Border pinBtn = CreateIconButton(_pinIconPath, "切换窗口置顶", delegate { ToggleTopmost(); });
            actions.Children.Add(pinBtn);

            // Collapse to pill button
            System.Windows.Shapes.Path collapsePath = CreateSvgPath("M 2.5 6 L 9.5 6", 1.5);
            Border collapseBtn = CreateIconButton(collapsePath, "收起成胶囊（双击顶部也可切换）", delegate { ToggleCollapsed(); });
            collapseBtn.Margin = new Thickness(0);
            actions.Children.Add(collapseBtn);

            Grid.SetColumn(actions, 1);
            header.Children.Add(actions);

            outer.Children.Add(header);

            // Dynamic sections container
            _sectionsPanel = new StackPanel();
            _sectionsPanel.Orientation = Orientation.Vertical;
            outer.Children.Add(_sectionsPanel);

            card.Child = outer;
            return card;
        }

        private Border BuildPillView()
        {
            Border pill = new Border();
            pill.Padding = new Thickness(11, 7, 9, 7);
            pill.MinWidth = 172;

            StackPanel row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.VerticalAlignment = VerticalAlignment.Center;

            _pillDot = CreateStatusDot();
            _pillDot.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(_pillDot);

            _pillItemsPanel = new StackPanel();
            _pillItemsPanel.Orientation = Orientation.Horizontal;
            _pillItemsPanel.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(_pillItemsPanel);

            // Subtle expand chevron
            System.Windows.Shapes.Path expandPath = CreateSvgPath("M 3 4.5 L 6 7.5 L 9 4.5", 1.45);
            Border expandBtn = CreateIconButton(expandPath, "展开额度卡片", delegate { ToggleCollapsed(); });
            expandBtn.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(expandBtn);

            pill.Child = row;
            return pill;
        }

        private Ellipse CreateStatusDot()
        {
            Ellipse dot = new Ellipse();
            dot.Width = 7;
            dot.Height = 7;
            dot.Fill = BrushFromHex(0x34, 0xD3, 0x99);
            dot.VerticalAlignment = VerticalAlignment.Center;
            DropShadowEffect glow = new DropShadowEffect();
            glow.Color = MediaColor.FromRgb(0x34, 0xD3, 0x99);
            glow.BlurRadius = 8;
            glow.ShadowDepth = 0;
            glow.Opacity = 0.75;
            dot.Effect = glow;
            return dot;
        }

        private System.Windows.Shapes.Path CreateSvgPath(string data, double thickness)
        {
            System.Windows.Shapes.Path p = new System.Windows.Shapes.Path();
            p.Data = Geometry.Parse(data);
            p.Stroke = BrushFromHex(0x98, 0xA2, 0xB8);
            p.StrokeThickness = thickness;
            p.StrokeStartLineCap = PenLineCap.Round;
            p.StrokeEndLineCap = PenLineCap.Round;
            p.StrokeLineJoin = PenLineJoin.Round;
            p.Width = 12;
            p.Height = 12;
            p.Stretch = Stretch.None;
            p.HorizontalAlignment = HorizontalAlignment.Center;
            p.VerticalAlignment = VerticalAlignment.Center;
            return p;
        }

        private Border CreateIconButton(System.Windows.Shapes.Path icon, string tooltip, Action onClick)
        {
            Border btn = new Border();
            btn.Width = 22;
            btn.Height = 22;
            btn.CornerRadius = new CornerRadius(6);
            btn.Background = System.Windows.Media.Brushes.Transparent;
            btn.Margin = new Thickness(0, 0, 2, 0);
            btn.Cursor = Cursors.Hand;
            btn.ToolTip = tooltip;
            btn.Child = icon;

            btn.MouseEnter += delegate
            {
                btn.Background = new SolidColorBrush(MediaColor.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
                icon.Stroke = BrushFromHex(0xF3, 0xF5, 0xF9);
            };
            btn.MouseLeave += delegate
            {
                btn.Background = System.Windows.Media.Brushes.Transparent;
                if (icon == _pinIconPath)
                {
                    UpdatePinIconVisual();
                }
                else
                {
                    icon.Stroke = BrushFromHex(0x98, 0xA2, 0xB8);
                }
            };
            btn.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs ev)
            {
                ev.Handled = true;
                onClick();
            };

            return btn;
        }

        private void UpdatePinIconVisual()
        {
            if (_pinIconPath == null) return;
            if (_settings.Topmost)
            {
                _pinIconPath.Stroke = BrushFromHex(0x60, 0xA5, 0xFA);
            }
            else
            {
                _pinIconPath.Stroke = BrushFromHex(0x70, 0x79, 0x8C);
            }
        }

        private void BuildContextMenu()
        {
            ContextMenu menu = new ContextMenu();

            _ctxCollapseItem = new MenuItem { Header = _settings.Collapsed ? "展开卡片" : "收起成胶囊" };
            _ctxCollapseItem.Click += delegate { ToggleCollapsed(); };
            menu.Items.Add(_ctxCollapseItem);

            MenuItem refreshItem = new MenuItem { Header = "立即刷新额度 (F5)" };
            refreshItem.Click += delegate { TriggerRefreshAsync(); };
            menu.Items.Add(refreshItem);

            menu.Items.Add(new Separator());

            _ctxTopmostItem = new MenuItem { Header = "窗口置顶", IsCheckable = true, IsChecked = _settings.Topmost };
            _ctxTopmostItem.Click += delegate { ToggleTopmost(); };
            menu.Items.Add(_ctxTopmostItem);

            _ctxAutostartItem = new MenuItem { Header = "开机自动启动", IsCheckable = true, IsChecked = IsAutostartEnabled() };
            _ctxAutostartItem.Click += delegate { ToggleAutostart(); };
            menu.Items.Add(_ctxAutostartItem);

            menu.Items.Add(new Separator());

            MenuItem resetPosItem = new MenuItem { Header = "复位到右上角 (Home)" };
            resetPosItem.Click += delegate { ResetToTopRight(); };
            menu.Items.Add(resetPosItem);

            MenuItem exitItem = new MenuItem { Header = "退出 QuotaGlass" };
            exitItem.Click += delegate { ExitApp(); };
            menu.Items.Add(exitItem);

            ContextMenu = menu;
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new Forms.NotifyIcon();
            _trayIcon.Text = "QuotaGlass - AI 额度悬浮窗";
            _trayIcon.Icon = CreateTrayIcon();
            _trayIcon.Visible = true;

            Forms.ContextMenuStrip cms = new Forms.ContextMenuStrip();

            _trayCollapseItem = new Forms.ToolStripMenuItem(_settings.Collapsed ? "展开卡片" : "收起成胶囊");
            _trayCollapseItem.Click += delegate { Dispatcher.BeginInvoke(new Action(ToggleCollapsed)); };
            cms.Items.Add(_trayCollapseItem);

            Forms.ToolStripMenuItem refreshItem = new Forms.ToolStripMenuItem("立即刷新额度");
            refreshItem.Click += delegate { Dispatcher.BeginInvoke(new Action(TriggerRefreshAsync)); };
            cms.Items.Add(refreshItem);

            cms.Items.Add(new Forms.ToolStripSeparator());

            _trayTopmostItem = new Forms.ToolStripMenuItem("窗口置顶");
            _trayTopmostItem.Checked = _settings.Topmost;
            _trayTopmostItem.Click += delegate { Dispatcher.BeginInvoke(new Action(ToggleTopmost)); };
            cms.Items.Add(_trayTopmostItem);

            _trayAutostartItem = new Forms.ToolStripMenuItem("开机自动启动");
            _trayAutostartItem.Checked = IsAutostartEnabled();
            _trayAutostartItem.Click += delegate { Dispatcher.BeginInvoke(new Action(ToggleAutostart)); };
            cms.Items.Add(_trayAutostartItem);

            cms.Items.Add(new Forms.ToolStripSeparator());

            Forms.ToolStripMenuItem resetPos = new Forms.ToolStripMenuItem("复位到右上角");
            resetPos.Click += delegate { Dispatcher.BeginInvoke(new Action(ResetToTopRight)); };
            cms.Items.Add(resetPos);

            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem("退出 QuotaGlass");
            exitItem.Click += delegate { Dispatcher.BeginInvoke(new Action(ExitApp)); };
            cms.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = cms;
            _trayIcon.MouseClick += delegate(object s, Forms.MouseEventArgs ev)
            {
                if (ev.Button == Forms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        Show();
                        Activate();
                    }));
                }
            };
        }

        private System.Drawing.Icon CreateTrayIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);

                // Dark frosted circle
                using (System.Drawing.SolidBrush bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(245, 22, 24, 32)))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                }
                // Subtle ring
                using (System.Drawing.Pen ring = new System.Drawing.Pen(System.Drawing.Color.FromArgb(90, 255, 255, 255), 1.5f))
                {
                    g.DrawEllipse(ring, 3, 3, 26, 26);
                }
                // Emerald-cyan arc
                using (System.Drawing.Pen arc = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 52, 211, 153), 3.2f))
                {
                    arc.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    arc.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    g.DrawArc(arc, 7, 7, 18, 18, -90, 240);
                }

                _trayHIcon = bmp.GetHicon();
                return System.Drawing.Icon.FromHandle(_trayHIcon);
            }
        }

        private void SetupTimersAndWatcher()
        {
            _debounceTimer = new DispatcherTimer();
            _debounceTimer.Interval = TimeSpan.FromMilliseconds(1200);
            _debounceTimer.Tick += delegate
            {
                _debounceTimer.Stop();
                TriggerCodexQuickRefreshAsync();
            };

            _tickTimer = new DispatcherTimer();
            _tickTimer.Interval = TimeSpan.FromSeconds(15);
            _tickTimer.Tick += delegate
            {
                UpdateSyncStatusLabel();
                RenderAll();
            };
            _tickTimer.Start();

            _autoRefreshTimer = new DispatcherTimer();
            _autoRefreshTimer.Interval = TimeSpan.FromMinutes(5);
            _autoRefreshTimer.Tick += delegate
            {
                TriggerRefreshAsync();
            };
            _autoRefreshTimer.Start();

            string cacheDir = System.IO.Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(cacheDir) && Directory.Exists(cacheDir))
            {
                try
                {
                    _watcher = new FileSystemWatcher(cacheDir, "usage-cache.json");
                    _watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName;
                    _watcher.Changed += OnCacheFileChanged;
                    _watcher.Created += OnCacheFileChanged;
                    _watcher.Renamed += OnCacheFileChanged;
                    _watcher.EnableRaisingEvents = true;
                }
                catch { }
            }

            foreach (Tuple<string, string, string> acc in DirectQuotaFetcher.DiscoverCodexAccounts())
            {
                string sessDir = System.IO.Path.Combine(acc.Item2, "sessions");
                if (!string.IsNullOrEmpty(sessDir) && Directory.Exists(sessDir))
                {
                    try
                    {
                        FileSystemWatcher w = new FileSystemWatcher(sessDir, "*.jsonl");
                        w.IncludeSubdirectories = true;
                        w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName;
                        w.Changed += OnCacheFileChanged;
                        w.Created += OnCacheFileChanged;
                        w.EnableRaisingEvents = true;
                        _codexWatchers.Add(w);
                    }
                    catch { }
                }
            }
        }

        private void OnCacheFileChanged(object sender, FileSystemEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }));
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            ReloadCacheAndRender();
            UpdateLayout();
            PositionWindowSafely();

            // Subtle fade-in
            Opacity = 0;
            DoubleAnimation fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220));
            fade.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            BeginAnimation(OpacityProperty, fade);

            // If cache is missing or older than 1 minute, do a silent live refresh right away
            if (!_latestFetchUtc.HasValue || (DateTime.UtcNow - _latestFetchUtc.Value).TotalMinutes > 1.0)
            {
                TriggerRefreshAsync();
            }
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_isExiting)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            SaveSettings();
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            foreach (FileSystemWatcher w in _codexWatchers)
            {
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Dispose();
                }
                catch { }
            }
            _codexWatchers.Clear();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            if (_trayHIcon != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(_trayHIcon);
                _trayHIcon = IntPtr.Zero;
            }
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5)
            {
                TriggerRefreshAsync();
            }
            else if (e.Key == Key.Home)
            {
                ResetToTopRight();
            }
            else if (e.Key == Key.Escape)
            {
                if (!_settings.Collapsed) ToggleCollapsed();
            }
        }

        private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleCollapsed();
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                    _settings.Left = Left;
                    _settings.Top = Top;
                    SaveSettings();
                }
                catch { }
            }
        }

        private void ToggleCollapsed()
        {
            double oldWidth = ActualWidth;
            bool anchorRight = IsOnRightHalfOfScreen();
            double oldRight = Left + oldWidth;

            _settings.Collapsed = !_settings.Collapsed;
            ApplyCollapsedVisualState(true);
            UpdateLayout();

            if (anchorRight && oldWidth > 0 && ActualWidth > 0)
            {
                Left = oldRight - ActualWidth;
                ClampToVisibleScreen();
            }

            _settings.Left = Left;
            _settings.Top = Top;
            SaveSettings();
            SyncMenuStates();
        }

        private void ApplyCollapsedVisualState(bool animate)
        {
            _cardContainer.Visibility = _settings.Collapsed ? Visibility.Collapsed : Visibility.Visible;
            _pillContainer.Visibility = _settings.Collapsed ? Visibility.Visible : Visibility.Collapsed;

            if (animate)
            {
                UIElement target = _settings.Collapsed ? (UIElement)_pillContainer : (UIElement)_cardContainer;
                target.Opacity = 0;
                DoubleAnimation fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170));
                fade.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
                target.BeginAnimation(OpacityProperty, fade);
            }
        }

        private void ToggleTopmost()
        {
            _settings.Topmost = !_settings.Topmost;
            Topmost = _settings.Topmost;
            UpdatePinIconVisual();
            SaveSettings();
            SyncMenuStates();
        }

        private void ToggleAutostart()
        {
            bool enable = !IsAutostartEnabled();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                {
                    if (key != null)
                    {
                        if (enable)
                        {
                            string exePath = Process.GetCurrentProcess().MainModule.FileName;
                            key.SetValue(RunRegistryValue, "\"" + exePath + "\"");
                        }
                        else
                        {
                            key.DeleteValue(RunRegistryValue, false);
                        }
                    }
                }
            }
            catch { }
            SyncMenuStates();
        }

        private bool IsAutostartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunRegistryValue);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        private void SyncMenuStates()
        {
            string collapseText = _settings.Collapsed ? "展开卡片" : "收起成胶囊";
            bool auto = IsAutostartEnabled();

            if (_ctxCollapseItem != null) _ctxCollapseItem.Header = collapseText;
            if (_ctxTopmostItem != null) _ctxTopmostItem.IsChecked = _settings.Topmost;
            if (_ctxAutostartItem != null) _ctxAutostartItem.IsChecked = auto;

            if (_trayCollapseItem != null) _trayCollapseItem.Text = collapseText;
            if (_trayTopmostItem != null) _trayTopmostItem.Checked = _settings.Topmost;
            if (_trayAutostartItem != null) _trayAutostartItem.Checked = auto;
        }

        private void ResetToTopRight()
        {
            Rect work = SystemParameters.WorkArea;
            Left = work.Right - (ActualWidth > 0 ? ActualWidth : CardWidth) - 22;
            Top = work.Top + 22;
            _settings.Left = Left;
            _settings.Top = Top;
            SaveSettings();
        }

        private void PositionWindowSafely()
        {
            if (double.IsNaN(_settings.Left) || double.IsNaN(_settings.Top))
            {
                ResetToTopRight();
                return;
            }
            Left = _settings.Left;
            Top = _settings.Top;
            ClampToVisibleScreen();
        }

        private bool IsOnRightHalfOfScreen()
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vWidth = SystemParameters.VirtualScreenWidth;
            return (Left + ActualWidth / 2.0) > (vLeft + vWidth / 2.0);
        }

        private void ClampToVisibleScreen()
        {
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vRight = vLeft + SystemParameters.VirtualScreenWidth;
            double vBottom = vTop + SystemParameters.VirtualScreenHeight;
            double w = ActualWidth > 0 ? ActualWidth : CardWidth;
            double h = ActualHeight > 0 ? ActualHeight : 160;

            if (Left + w < vLeft + 40 || Left > vRight - 40 || Top + h < vTop + 40 || Top > vBottom - 40)
            {
                ResetToTopRight();
            }
        }

        private void ExitApp()
        {
            _isExiting = true;
            Close();
            Application.Current.Shutdown();
        }

        private void TriggerRefreshAsync()
        {
            if (_isRefreshing) return;

            _isRefreshing = true;
            SetRefreshingVisual(true);

            Task.Run(delegate
            {
                ProviderGroup agyResult = null;
                List<ProviderGroup> codexResults = new List<ProviderGroup>();
                try
                {
                    Task<ProviderGroup> tAgy = Task.Run(delegate { return DirectQuotaFetcher.FetchAntigravityLive(); });
                    Task<List<ProviderGroup>> tCodex = Task.Run(delegate { return DirectQuotaFetcher.FetchAllCodexLive(); });
                    Task.WaitAll(new Task[] { tAgy, tCodex }, 25000);
                    if (tAgy.IsCompleted && !tAgy.IsFaulted) agyResult = tAgy.Result;
                    if (tCodex.IsCompleted && !tCodex.IsFaulted && tCodex.Result != null) codexResults = tCodex.Result;
                    if (codexResults.Count == 0)
                    {
                        ProviderGroup fb = ReadLatestCodexFromSessions();
                        if (fb != null) codexResults.Add(fb);
                    }
                }
                catch { }
                finally
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _isRefreshing = false;
                        ApplyLiveResults(agyResult, codexResults);
                        SetRefreshingVisual(false);
                        RenderAll();
                    }));
                }
            });
        }

        private void TriggerCodexQuickRefreshAsync()
        {
            if (_isRefreshing || _isCodexRefreshing) return;
            _isCodexRefreshing = true;

            Task.Run(delegate
            {
                List<ProviderGroup> codexResults = new List<ProviderGroup>();
                try
                {
                    codexResults = DirectQuotaFetcher.FetchAllCodexLive();
                    if (codexResults.Count == 0)
                    {
                        ProviderGroup fb = ReadLatestCodexFromSessions();
                        if (fb != null) codexResults.Add(fb);
                    }
                }
                catch { }
                finally
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _isCodexRefreshing = false;
                        if (codexResults.Count > 0)
                        {
                            ApplyLiveResults(null, codexResults);
                            UpdateSyncStatusLabel();
                            RenderAll();
                        }
                    }));
                }
            });
        }

        private void ApplyLiveResults(ProviderGroup agyGroup, List<ProviderGroup> codexGroups)
        {
            bool changed = false;
            if (agyGroup != null && agyGroup.Items.Count > 0)
            {
                UpsertProviderGroup(_groups, agyGroup);
                changed = true;
            }
            if (codexGroups != null)
            {
                foreach (ProviderGroup cg in codexGroups)
                {
                    if (cg != null && cg.Items.Count > 0)
                    {
                        UpsertProviderGroup(_groups, cg);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                _groups.Sort(delegate(ProviderGroup a, ProviderGroup b)
                {
                    int ra = ProviderSortRank(a.ProviderId);
                    int rb = ProviderSortRank(b.ProviderId);
                    if (ra != rb) return ra.CompareTo(rb);
                    return string.Compare(a.ProviderId, b.ProviderId, StringComparison.OrdinalIgnoreCase);
                });

                DateTime? newest = _latestFetchUtc;
                foreach (ProviderGroup g in _groups)
                {
                    if (g.FetchedAtUtc.HasValue && (!newest.HasValue || g.FetchedAtUtc.Value > newest.Value))
                    {
                        newest = g.FetchedAtUtc.Value;
                    }
                }
                _latestFetchUtc = newest;
                DirectQuotaFetcher.SaveLiveCache(_liveCachePath, _groups);
            }
        }

        private static void UpsertProviderGroup(List<ProviderGroup> list, ProviderGroup incoming)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].ProviderId, incoming.ProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    list[i] = incoming;
                    return;
                }
            }
            list.Add(incoming);
        }

        private void SetRefreshingVisual(bool active)
        {
            if (_refreshRotate == null) return;
            if (active)
            {
                if (_syncStatusText != null) _syncStatusText.Text = "同步中…";
                DoubleAnimation spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900));
                spin.RepeatBehavior = RepeatBehavior.Forever;
                _refreshRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
                SetStatusDotColor(MediaColor.FromRgb(0x60, 0xA5, 0xFA));
            }
            else
            {
                _refreshRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                _refreshRotate.Angle = 0;
                UpdateSyncStatusLabel();
            }
        }

        private void SetStatusDotColor(MediaColor color)
        {
            SolidColorBrush brush = new SolidColorBrush(color);
            if (_headerDot != null)
            {
                _headerDot.Fill = brush;
                DropShadowEffect eff = _headerDot.Effect as DropShadowEffect;
                if (eff != null) eff.Color = color;
            }
            if (_pillDot != null)
            {
                _pillDot.Fill = brush;
                DropShadowEffect eff = _pillDot.Effect as DropShadowEffect;
                if (eff != null) eff.Color = color;
            }
        }

        private void ReloadCacheAndRender()
        {
            List<ProviderGroup> parsed = ParseUsageCache();
            if (parsed != null)
            {
                _groups = parsed;
            }
            UpdateSyncStatusLabel();
            RenderAll();
        }

        private List<ProviderGroup> ParseUsageCache()
        {
            string sourcePath = File.Exists(_liveCachePath) ? _liveCachePath : _cachePath;
            if (!File.Exists(sourcePath))
            {
                List<ProviderGroup> fallback = new List<ProviderGroup>();
                DateTime? newestFb = null;
                MergeLatestCodexSession(fallback, ref newestFb);
                _latestFetchUtc = newestFb;
                return fallback;
            }

            string text = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        text = sr.ReadToEnd();
                    }
                    break;
                }
                catch
                {
                    Thread.Sleep(60);
                }
            }
            if (string.IsNullOrEmpty(text)) return null;

            try
            {
                Dictionary<string, object> root = _json.Deserialize<Dictionary<string, object>>(text);
                if (root == null) return new List<ProviderGroup>();

                Dictionary<string, object> providers = GetDict(root, "providers");
                if (providers == null || providers.Count == 0)
                {
                    providers = GetDict(root, "display_snapshots");
                }
                if (providers == null) return new List<ProviderGroup>();

                List<ProviderGroup> list = new List<ProviderGroup>();
                DateTime? newest = null;

                // Preferred order: antigravity first, then codex*, then claude*, then others
                List<string> keys = new List<string>(providers.Keys);
                keys.Sort(delegate(string a, string b)
                {
                    int ra = ProviderSortRank(a);
                    int rb = ProviderSortRank(b);
                    if (ra != rb) return ra.CompareTo(rb);
                    return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                });

                foreach (string key in keys)
                {
                    Dictionary<string, object> pObj = providers[key] as Dictionary<string, object>;
                    if (pObj == null) continue;

                    ArrayList windows = pObj.ContainsKey("windows") ? pObj["windows"] as ArrayList : null;
                    if (windows == null || windows.Count == 0) continue;

                    ProviderGroup grp = new ProviderGroup();
                    grp.ProviderId = key;
                    grp.DisplayTitle = FormatProviderSectionTitle(key);
                    grp.IsStale = GetBool(pObj, "stale");
                    grp.FetchedAtUtc = ParseIsoUtc(GetString(pObj, "fetched_at"));
                    if (grp.FetchedAtUtc.HasValue && (!newest.HasValue || grp.FetchedAtUtc.Value > newest.Value))
                    {
                        newest = grp.FetchedAtUtc.Value;
                    }

                    foreach (object wRaw in windows)
                    {
                        Dictionary<string, object> w = wRaw as Dictionary<string, object>;
                        if (w == null) continue;

                        QuotaWindowItem item = new QuotaWindowItem();
                        item.ProviderId = key;
                        item.WindowId = GetString(w, "id");
                        item.Label = FormatWindowLabel(key, item.WindowId, GetString(w, "label"));
                        item.UsedPct = GetDouble(w, "used_pct");
                        item.ResetsAtUtc = ParseIsoUtc(GetString(w, "resets_at"));
                        item.IsStale = grp.IsStale;
                        grp.Items.Add(item);
                    }

                    // Order Antigravity items nicely: gemini 5h, gemini 7d, 3p 5h, 3p 7d
                    grp.Items.Sort(delegate(QuotaWindowItem x, QuotaWindowItem y)
                    {
                        return WindowSortRank(x.WindowId).CompareTo(WindowSortRank(y.WindowId));
                    });

                    if (grp.Items.Count > 0) list.Add(grp);
                }

                MergeLatestCodexSession(list, ref newest);

                list.Sort(delegate(ProviderGroup a, ProviderGroup b)
                {
                    int ra = ProviderSortRank(a.ProviderId);
                    int rb = ProviderSortRank(b.ProviderId);
                    if (ra != rb) return ra.CompareTo(rb);
                    return string.Compare(a.ProviderId, b.ProviderId, StringComparison.OrdinalIgnoreCase);
                });

                _latestFetchUtc = newest;
                return list;
            }
            catch
            {
                return null;
            }
        }

        private void MergeLatestCodexSession(List<ProviderGroup> list, ref DateTime? newest)
        {
            ProviderGroup liveCodex = ReadLatestCodexFromSessions();
            if (liveCodex == null || liveCodex.Items.Count == 0) return;

            ProviderGroup existing = null;
            int existingIdx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].ProviderId, "codex", StringComparison.OrdinalIgnoreCase))
                {
                    existing = list[i];
                    existingIdx = i;
                    break;
                }
            }

            bool shouldReplace = false;
            if (existing == null)
            {
                shouldReplace = true;
            }
            else if (!existing.FetchedAtUtc.HasValue)
            {
                shouldReplace = true;
            }
            else if (liveCodex.FetchedAtUtc.HasValue && liveCodex.FetchedAtUtc.Value > existing.FetchedAtUtc.Value)
            {
                shouldReplace = true;
            }

            if (shouldReplace)
            {
                if (existingIdx >= 0) list[existingIdx] = liveCodex;
                else list.Add(liveCodex);

                if (liveCodex.FetchedAtUtc.HasValue && (!newest.HasValue || liveCodex.FetchedAtUtc.Value > newest.Value))
                {
                    newest = liveCodex.FetchedAtUtc.Value;
                }
            }
        }

        private ProviderGroup ReadLatestCodexFromSessions()
        {
            if (string.IsNullOrEmpty(_codexSessionsDir) || !Directory.Exists(_codexSessionsDir)) return null;

            try
            {
                DirectoryInfo root = new DirectoryInfo(_codexSessionsDir);
                List<FileInfo> files = new List<FileInfo>();
                foreach (FileInfo fi in root.EnumerateFiles("*.jsonl", SearchOption.AllDirectories))
                {
                    files.Add(fi);
                }
                if (files.Count == 0) return null;

                files.Sort(delegate(FileInfo a, FileInfo b)
                {
                    return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                });

                int maxScan = Math.Min(15, files.Count);
                DateTime? bestTs = null;
                double bestUsedPct = 0.0;
                DateTime? bestResetsUtc = null;

                for (int i = 0; i < maxScan; i++)
                {
                    FileInfo fi = files[i];
                    // If we already found a reading newer than this file's last write time, we can stop scanning older files
                    if (bestTs.HasValue && fi.LastWriteTimeUtc < bestTs.Value.AddSeconds(-5))
                    {
                        break;
                    }

                    DateTime? lineTs;
                    double usedPct;
                    DateTime? resetsUtc;
                    if (TryReadLastRateLimitFromJsonl(fi, out lineTs, out usedPct, out resetsUtc))
                    {
                        DateTime effectiveTs = lineTs.HasValue ? lineTs.Value : fi.LastWriteTimeUtc;
                        if (!bestTs.HasValue || effectiveTs > bestTs.Value)
                        {
                            bestTs = effectiveTs;
                            bestUsedPct = usedPct;
                            bestResetsUtc = resetsUtc;
                        }
                    }
                }

                if (!bestTs.HasValue) return null;

                // If the recorded window reset time has already elapsed, show 0% used (100% remaining)
                if (bestResetsUtc.HasValue && bestResetsUtc.Value <= DateTime.UtcNow)
                {
                    bestUsedPct = 0.0;
                }

                ProviderGroup grp = new ProviderGroup();
                grp.ProviderId = "codex";
                grp.DisplayTitle = "CODEX";
                grp.IsStale = false;
                grp.FetchedAtUtc = bestTs;

                QuotaWindowItem item = new QuotaWindowItem();
                item.ProviderId = "codex";
                item.WindowId = "usage";
                item.Label = "Codex";
                item.UsedPct = bestUsedPct;
                item.ResetsAtUtc = bestResetsUtc;
                item.IsStale = false;
                grp.Items.Add(item);

                return grp;
            }
            catch
            {
                return null;
            }
        }

        private bool TryReadLastRateLimitFromJsonl(FileInfo fi, out DateTime? lineTsUtc, out double usedPct, out DateTime? resetsUtc)
        {
            lineTsUtc = null;
            usedPct = 0.0;
            resetsUtc = null;

            int[] chunkSizes = new int[] { 262144, 1048576 };
            foreach (int maxBytes in chunkSizes)
            {
                string tail = ReadFileTailUtf8(fi.FullName, maxBytes);
                if (string.IsNullOrEmpty(tail)) return false;

                string[] lines = tail.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int idx = lines.Length - 1; idx >= 0; idx--)
                {
                    string line = lines[idx].Trim();
                    if (line.Length < 20 || line[0] != '{') continue;
                    if (line.IndexOf("\"rate_limits\"", StringComparison.Ordinal) < 0) continue;
                    if (line.IndexOf("\"used_percent\"", StringComparison.Ordinal) < 0) continue;

                    try
                    {
                        Dictionary<string, object> obj = _json.Deserialize<Dictionary<string, object>>(line);
                        if (obj == null) continue;
                        Dictionary<string, object> payload = GetDict(obj, "payload");
                        Dictionary<string, object> rl = GetDict(payload, "rate_limits");
                        if (rl == null) continue;

                        string limitId = GetString(rl, "limit_id");
                        if (!string.IsNullOrEmpty(limitId) && !string.Equals(limitId, "codex", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        Dictionary<string, object> primary = GetDict(rl, "primary");
                        if (primary == null || !primary.ContainsKey("used_percent") || primary["used_percent"] == null)
                        {
                            continue;
                        }

                        usedPct = GetDouble(primary, "used_percent");
                        lineTsUtc = ParseIsoUtc(GetString(obj, "timestamp"));

                        if (primary.ContainsKey("resets_at") && primary["resets_at"] != null)
                        {
                            double epoch = GetDouble(primary, "resets_at");
                            if (epoch > 1000000000.0)
                            {
                                resetsUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(epoch);
                            }
                        }
                        return true;
                    }
                    catch { }
                }

                if (fi.Length <= maxBytes) break;
            }
            return false;
        }

        private static string ReadFileTailUtf8(string path, int maxBytes)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length == 0) return "";
                    int toRead = (int)Math.Min((long)maxBytes, fs.Length);
                    fs.Seek(-toRead, SeekOrigin.End);
                    byte[] buf = new byte[toRead];
                    int total = 0;
                    while (total < toRead)
                    {
                        int n = fs.Read(buf, total, toRead - total);
                        if (n <= 0) break;
                        total += n;
                    }
                    return Encoding.UTF8.GetString(buf, 0, total);
                }
            }
            catch
            {
                return "";
            }
        }

        private static int ProviderSortRank(string id)
        {
            string lower = id.ToLowerInvariant();
            if (lower == "antigravity") return 0;
            if (lower == "codex") return 1;
            if (lower.StartsWith("codex-")) return 2;
            if (lower.StartsWith("claude")) return 3;
            return 4;
        }

        private static int WindowSortRank(string wid)
        {
            if (string.IsNullOrEmpty(wid)) return 50;
            string l = wid.ToLowerInvariant();
            if (l == "gemini-5h") return 0;
            if (l == "gemini-weekly") return 1;
            if (l == "3p-5h") return 2;
            if (l == "3p-weekly") return 3;
            if (l.Contains("five") || l.Contains("5h")) return 10;
            if (l.Contains("seven") || l.Contains("7d") || l == "usage") return 11;
            return 20;
        }

        private static string FormatProviderSectionTitle(string providerId)
        {
            string l = providerId.ToLowerInvariant();
            if (l == "antigravity") return "ANTIGRAVITY";
            if (l == "codex") return "CODEX";
            if (l.StartsWith("codex-")) return "CODEX " + providerId.Substring(6).ToUpperInvariant();
            if (l == "claude") return "CLAUDE";
            return providerId.ToUpperInvariant();
        }

        private static string FormatWindowLabel(string providerId, string windowId, string rawLabel)
        {
            string pl = (providerId ?? "").ToLowerInvariant();
            string wl = (windowId ?? "").ToLowerInvariant();

            if (pl == "antigravity")
            {
                if (wl == "gemini-5h") return "Gemini 5h";
                if (wl == "gemini-weekly") return "Gemini 7d";
                if (wl == "3p-5h") return "Claude 5h";
                if (wl == "3p-weekly") return "Claude 7d";
            }
            if (!string.IsNullOrEmpty(rawLabel) && pl.StartsWith("codex"))
            {
                if (rawLabel.StartsWith("Codex", StringComparison.OrdinalIgnoreCase)) return rawLabel;
            }
            if (pl == "codex")
            {
                return "Codex B";
            }
            if (pl == "codex-personal")
            {
                if (wl.Contains("5h")) return "Codex P 5h";
                if (wl.Contains("7d")) return "Codex P 7d";
                return "Codex P";
            }
            if (pl.StartsWith("codex-"))
            {
                return "Codex " + providerId.Substring(6);
            }
            if (!string.IsNullOrEmpty(rawLabel)) return rawLabel;
            return windowId ?? "额度";
        }

        private void UpdateSyncStatusLabel()
        {
            if (_isRefreshing) return;
            if (!_latestFetchUtc.HasValue)
            {
                if (_syncStatusText != null) _syncStatusText.Text = "暂无缓存";
                SetStatusDotColor(MediaColor.FromRgb(0xF5, 0x9E, 0x0B));
                return;
            }

            TimeSpan age = DateTime.UtcNow - _latestFetchUtc.Value;
            string ageText;
            if (age.TotalSeconds < 60) ageText = "刚刚";
            else if (age.TotalMinutes < 60) ageText = string.Format("{0}m前", (int)age.TotalMinutes);
            else ageText = string.Format("{0}h前", (int)age.TotalHours);

            if (_syncStatusText != null) _syncStatusText.Text = ageText;

            // Color dot by tightest active remaining pct
            double minRem = 100.0;
            bool anyFresh = false;
            foreach (ProviderGroup g in _groups)
            {
                if (!g.IsStale) anyFresh = true;
                foreach (QuotaWindowItem it in g.Items)
                {
                    if (it.RemainingPct < minRem) minRem = it.RemainingPct;
                }
            }
            if (!anyFresh)
            {
                SetStatusDotColor(MediaColor.FromRgb(0xF5, 0x9E, 0x0B));
            }
            else if (minRem <= 10.0)
            {
                SetStatusDotColor(MediaColor.FromRgb(0xFB, 0x71, 0x85));
            }
            else if (minRem <= 35.0)
            {
                SetStatusDotColor(MediaColor.FromRgb(0xFB, 0xBF, 0x24));
            }
            else
            {
                SetStatusDotColor(MediaColor.FromRgb(0x34, 0xD3, 0x99));
            }
        }

        private void RenderAll()
        {
            RenderCardSections();
            RenderPillItems();
        }

        private void RenderCardSections()
        {
            if (_sectionsPanel == null) return;
            _sectionsPanel.Children.Clear();

            if (_groups.Count == 0)
            {
                TextBlock empty = new TextBlock();
                empty.Text = "正在获取 Antigravity / Codex 额度…";
                empty.FontFamily = UiFont;
                empty.FontSize = 11.5;
                empty.Foreground = BrushFromHex(0x88, 0x92, 0xA6);
                empty.Margin = new Thickness(0, 6, 0, 4);
                _sectionsPanel.Children.Add(empty);
                return;
            }

            for (int gi = 0; gi < _groups.Count; gi++)
            {
                ProviderGroup grp = _groups[gi];

                // Subtle hairline divider
                Border divider = new Border();
                divider.Height = 1;
                divider.Background = new SolidColorBrush(MediaColor.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
                divider.Margin = new Thickness(0, gi == 0 ? 0 : 9, 0, 9);
                _sectionsPanel.Children.Add(divider);

                for (int ii = 0; ii < grp.Items.Count; ii++)
                {
                    UIElement row = CreateQuotaRow(grp.Items[ii], ii == grp.Items.Count - 1);
                    _sectionsPanel.Children.Add(row);
                }
            }
        }

        private UIElement CreateQuotaRow(QuotaWindowItem item, bool isLast)
        {
            StackPanel row = new StackPanel();
            row.Orientation = Orientation.Vertical;
            row.Margin = new Thickness(0, 0, 0, isLast ? 2 : 9);

            double remaining = item.RemainingPct;
            double displayPct = remaining;

            // Top line: Label | Reset Countdown + Percentage
            Grid top = new Grid();
            top.Margin = new Thickness(0, 0, 0, 5);
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock nameTb = new TextBlock();
            nameTb.Text = item.Label;
            nameTb.FontFamily = UiFont;
            nameTb.FontSize = 11.5;
            nameTb.FontWeight = FontWeights.Medium;
            nameTb.Foreground = BrushFromHex(0xE2, 0xE7, 0xF0);
            nameTb.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(nameTb, 0);
            top.Children.Add(nameTb);

            StackPanel rightStack = new StackPanel();
            rightStack.Orientation = Orientation.Horizontal;
            rightStack.VerticalAlignment = VerticalAlignment.Center;

            string resetText = FormatResetCountdown(item.ResetsAtUtc);
            if (!string.IsNullOrEmpty(resetText))
            {
                TextBlock resetTb = new TextBlock();
                resetTb.Text = resetText;
                resetTb.FontFamily = UiFont;
                resetTb.FontSize = 10.0;
                resetTb.Foreground = BrushFromHex(0x78, 0x82, 0x97);
                resetTb.Margin = new Thickness(0, 1, 7, 0);
                resetTb.VerticalAlignment = VerticalAlignment.Center;
                Typography.SetNumeralAlignment(resetTb, FontNumeralAlignment.Tabular);
                rightStack.Children.Add(resetTb);
            }

            TextBlock pctTb = new TextBlock();
            pctTb.Text = string.Format("{0:0}%", Math.Round(displayPct));
            pctTb.FontFamily = UiFont;
            pctTb.FontSize = 12.0;
            pctTb.FontWeight = FontWeights.SemiBold;
            pctTb.Foreground = GetPercentageTextBrush(remaining);
            pctTb.MinWidth = 34;
            pctTb.TextAlignment = TextAlignment.Right;
            pctTb.VerticalAlignment = VerticalAlignment.Center;
            Typography.SetNumeralAlignment(pctTb, FontNumeralAlignment.Tabular);
            rightStack.Children.Add(pctTb);

            Grid.SetColumn(rightStack, 1);
            top.Children.Add(rightStack);
            row.Children.Add(top);

            // Progress bar track
            double trackWidth = CardWidth - 30.0;
            Border track = new Border();
            track.Height = 5.0;
            track.Width = trackWidth;
            track.CornerRadius = new CornerRadius(2.5);
            track.Background = new SolidColorBrush(MediaColor.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            track.HorizontalAlignment = HorizontalAlignment.Left;
            track.ClipToBounds = true;

            double fillFraction = Math.Max(0.0, Math.Min(1.0, displayPct / 100.0));
            double fillWidth = fillFraction > 0.005 ? Math.Max(5.0, trackWidth * fillFraction) : 0.0;

            Border fill = new Border();
            fill.Height = 5.0;
            fill.Width = fillWidth;
            fill.CornerRadius = new CornerRadius(2.5);
            fill.HorizontalAlignment = HorizontalAlignment.Left;
            fill.Background = GetBarGradientBrush(remaining);

            track.Child = fill;
            row.Children.Add(track);

            return row;
        }

        private void RenderPillItems()
        {
            if (_pillItemsPanel == null) return;
            _pillItemsPanel.Children.Clear();

            List<Tuple<string, double>> chips = new List<Tuple<string, double>>();
            foreach (ProviderGroup g in _groups)
            {
                if (g.ProviderId == "antigravity")
                {
                    QuotaWindowItem gem = FindItem(g, "gemini-5h") ?? FindItem(g, "gemini-weekly");
                    QuotaWindowItem third = FindItem(g, "3p-5h") ?? FindItem(g, "3p-weekly");
                    if (gem != null) chips.Add(Tuple.Create("Gemini", gem.RemainingPct));
                    if (third != null) chips.Add(Tuple.Create("Claude", third.RemainingPct));
                }
                else if (g.ProviderId.StartsWith("codex"))
                {
                    QuotaWindowItem cx = FindItem(g, "5h") ?? g.Items[0];
                    string tag;
                    if (g.ProviderId == "codex")
                    {
                        bool hasOtherCodex = false;
                        foreach (ProviderGroup og in _groups)
                        {
                            if (og.ProviderId.StartsWith("codex-", StringComparison.OrdinalIgnoreCase)) { hasOtherCodex = true; break; }
                        }
                        tag = hasOtherCodex ? "B" : "Codex";
                    }
                    else if (g.ProviderId == "codex-personal")
                    {
                        tag = "P";
                    }
                    else
                    {
                        tag = g.ProviderId.Substring(6);
                    }
                    chips.Add(Tuple.Create(tag, cx.RemainingPct));
                }
                else if (g.Items.Count > 0)
                {
                    chips.Add(Tuple.Create(g.ProviderId, g.Items[0].RemainingPct));
                }
            }

            if (chips.Count == 0)
            {
                TextBlock tb = new TextBlock();
                tb.Text = "额度";
                tb.FontFamily = UiFont;
                tb.FontSize = 11.5;
                tb.Foreground = BrushFromHex(0xB8, 0xC2, 0xD6);
                _pillItemsPanel.Children.Add(tb);
                return;
            }

            for (int i = 0; i < chips.Count; i++)
            {
                if (i > 0)
                {
                    TextBlock sep = new TextBlock();
                    sep.Text = "·";
                    sep.FontFamily = UiFont;
                    sep.FontSize = 11.5;
                    sep.Foreground = BrushFromHex(0x4C, 0x55, 0x69);
                    sep.Margin = new Thickness(6, 0, 6, 0);
                    sep.VerticalAlignment = VerticalAlignment.Center;
                    _pillItemsPanel.Children.Add(sep);
                }

                double rem = chips[i].Item2;

                TextBlock label = new TextBlock();
                label.Text = chips[i].Item1 + " ";
                label.FontFamily = UiFont;
                label.FontSize = 11.0;
                label.Foreground = BrushFromHex(0x8E, 0x98, 0xAD);
                label.VerticalAlignment = VerticalAlignment.Center;
                _pillItemsPanel.Children.Add(label);

                TextBlock val = new TextBlock();
                val.Text = string.Format("{0:0}%", Math.Round(rem));
                val.FontFamily = UiFont;
                val.FontSize = 11.5;
                val.FontWeight = FontWeights.SemiBold;
                val.Foreground = GetPercentageTextBrush(rem);
                val.VerticalAlignment = VerticalAlignment.Center;
                Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
                _pillItemsPanel.Children.Add(val);
            }
        }

        private static QuotaWindowItem FindItem(ProviderGroup grp, string windowId)
        {
            foreach (QuotaWindowItem it in grp.Items)
            {
                if (string.Equals(it.WindowId, windowId, StringComparison.OrdinalIgnoreCase)) return it;
            }
            return null;
        }

        private static MediaBrush GetPercentageTextBrush(double remainingPct)
        {
            if (remainingPct <= 15.0) return BrushFromHex(0xFB, 0x71, 0x85);
            if (remainingPct <= 40.0) return BrushFromHex(0xFB, 0xBF, 0x24);
            return BrushFromHex(0xF1, 0xF5, 0xF9);
        }

        private static LinearGradientBrush GetBarGradientBrush(double remainingPct)
        {
            LinearGradientBrush b = new LinearGradientBrush();
            b.StartPoint = new MediaPoint(0, 0.5);
            b.EndPoint = new MediaPoint(1, 0.5);

            if (remainingPct <= 15.0)
            {
                b.GradientStops.Add(new GradientStop(MediaColor.FromRgb(0xF4, 0x3F, 0x5E), 0.0));
                b.GradientStops.Add(new GradientStop(MediaColor.FromRgb(0xFB, 0x71, 0x85), 1.0));
            }
            else if (remainingPct <= 40.0)
            {
                b.GradientStops.Add(new GradientStop(MediaColor.FromRgb(0xF5, 0x9E, 0x0B), 0.0));
                b.GradientStops.Add(new GradientStop(MediaColor.FromRgb(0xFC, 0xD3, 0x4D), 1.0));
            }
            else
            {
                b.GradientStops.Add(new GradientStop(MediaColor.FromRgb(0x34, 0xD3, 0x99), 0.0));
                b.GradientStops.Add(new GradientStop(MediaColor.FromRgb(0x38, 0xBD, 0xF8), 1.0));
            }
            return b;
        }

        private static string FormatResetCountdown(DateTime? resetsUtc)
        {
            if (!resetsUtc.HasValue) return "";
            if (resetsUtc.Value.Year < 2000) return "";

            TimeSpan diff = resetsUtc.Value - DateTime.UtcNow;
            if (diff.TotalSeconds <= 0) return "即将重置";
            if (diff.TotalDays >= 1.0)
            {
                return string.Format("{0}天{1}时", (int)diff.TotalDays, diff.Hours);
            }
            if (diff.TotalHours >= 1.0)
            {
                return string.Format("{0}h {1:00}m", (int)diff.TotalHours, diff.Minutes);
            }
            return string.Format("{0}m", Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes)));
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                string raw = File.ReadAllText(_settingsPath, Encoding.UTF8);
                Dictionary<string, object> d = _json.Deserialize<Dictionary<string, object>>(raw);
                if (d == null) return;
                if (d.ContainsKey("Left") && d["Left"] != null) _settings.Left = Convert.ToDouble(d["Left"]);
                if (d.ContainsKey("Top") && d["Top"] != null) _settings.Top = Convert.ToDouble(d["Top"]);
                if (d.ContainsKey("Collapsed")) _settings.Collapsed = Convert.ToBoolean(d["Collapsed"]);
                if (d.ContainsKey("Topmost")) _settings.Topmost = Convert.ToBoolean(d["Topmost"]);
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                if (!Directory.Exists(_settingsDir)) Directory.CreateDirectory(_settingsDir);
                Dictionary<string, object> d = new Dictionary<string, object>();
                if (!double.IsNaN(_settings.Left)) d["Left"] = Math.Round(_settings.Left);
                if (!double.IsNaN(_settings.Top)) d["Top"] = Math.Round(_settings.Top);
                d["Collapsed"] = _settings.Collapsed;
                d["Topmost"] = _settings.Topmost;
                File.WriteAllText(_settingsPath, _json.Serialize(d), new UTF8Encoding(false));
            }
            catch { }
        }

        private static SolidColorBrush BrushFromHex(byte r, byte g, byte b)
        {
            return new SolidColorBrush(MediaColor.FromRgb(r, g, b));
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString();
        }

        private static bool GetBool(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return false;
            try { return Convert.ToBoolean(d[key]); } catch { return false; }
        }

        private static double GetDouble(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0.0;
            try { return Convert.ToDouble(d[key]); } catch { return 0.0; }
        }

        private static DateTime? ParseIsoUtc(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return null;
            DateTimeOffset dto;
            if (DateTimeOffset.TryParse(iso, out dto))
            {
                return dto.UtcDateTime;
            }
            return null;
        }
    }

    public static class DirectQuotaFetcher
    {
        private static readonly JavaScriptSerializer Json = CreateSerializer();

        private static JavaScriptSerializer CreateSerializer()
        {
            JavaScriptSerializer s = new JavaScriptSerializer();
            s.MaxJsonLength = 16 * 1024 * 1024;
            return s;
        }

        public static string FindAgyExe()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string defaultPath = System.IO.Path.Combine(localApp, "agy", "bin", "agy.exe");
            if (File.Exists(defaultPath)) return defaultPath;

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathEnv.Split(';'))
            {
                if (string.IsNullOrEmpty(dir)) continue;
                try
                {
                    string candidate = System.IO.Path.Combine(dir.Trim(), "agy.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        public static string FindCodexExe()
        {
            // 1. Official WindowsApps MSIX package via user AppModel registry (always finds latest installed version!)
            try
            {
                const string pkgKeyPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
                using (RegistryKey pkgs = Registry.CurrentUser.OpenSubKey(pkgKeyPath, false))
                {
                    if (pkgs != null)
                    {
                        List<string> matchingNames = new List<string>();
                        foreach (string name in pkgs.GetSubKeyNames())
                        {
                            if (name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
                            {
                                matchingNames.Add(name);
                            }
                        }
                        matchingNames.Sort(StringComparer.OrdinalIgnoreCase);
                        matchingNames.Reverse();
                        foreach (string name in matchingNames)
                        {
                            using (RegistryKey sub = pkgs.OpenSubKey(name, false))
                            {
                                if (sub == null) continue;
                                object rootObj = sub.GetValue("PackageRootFolder");
                                if (rootObj == null) continue;
                                string candidate = System.IO.Path.Combine(rootObj.ToString(), "app", "resources", "codex.exe");
                                if (File.Exists(candidate)) return candidate;
                            }
                        }
                    }
                }
            }
            catch { }

            // 2. Currently running codex or ChatGPT process
            try
            {
                string fallbackRunning = null;
                foreach (Process p in Process.GetProcessesByName("codex"))
                {
                    try
                    {
                        string path = p.MainModule.FileName;
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                        {
                            if (path.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) return path;
                            if (fallbackRunning == null) fallbackRunning = path;
                        }
                    }
                    catch { }
                }
                if (fallbackRunning != null) return fallbackRunning;
            }
            catch { }

            // 3. VS Code extension fallback
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string extDir = System.IO.Path.Combine(home, ".vscode", "extensions");
                if (Directory.Exists(extDir))
                {
                    string[] dirs = Directory.GetDirectories(extDir, "openai.chatgpt-*");
                    Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                    Array.Reverse(dirs);
                    foreach (string d in dirs)
                    {
                        string candidate = System.IO.Path.Combine(d, "bin", "windows-x86_64", "codex.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { }

            return null;
        }

        public static ProviderGroup FetchAntigravityLive()
        {
            string agyExe = FindAgyExe();
            if (string.IsNullOrEmpty(agyExe)) return null;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = agyExe;
                psi.Arguments = "-p /usage --output-format json --print-timeout 20s";
                psi.WorkingDirectory = System.IO.Path.GetTempPath();
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;

                string output = "";
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return null;
                    Task<string> readTask = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(22000))
                    {
                        try { p.Kill(); } catch { }
                        return null;
                    }
                    output = readTask.Wait(2000) ? readTask.Result : "";
                }

                if (string.IsNullOrEmpty(output)) return null;
                int jsonStart = output.IndexOf('{');
                if (jsonStart < 0) return null;
                string jsonText = output.Substring(jsonStart);

                Dictionary<string, object> root = Json.Deserialize<Dictionary<string, object>>(jsonText);
                Dictionary<string, object> cmd = GetDict(root, "command");
                Dictionary<string, object> data = GetDict(cmd, "data");
                ArrayList groups = data != null && data.ContainsKey("groups") ? data["groups"] as ArrayList : null;
                if (groups == null || groups.Count == 0) return null;

                ProviderGroup grp = new ProviderGroup();
                grp.ProviderId = "antigravity";
                grp.DisplayTitle = "ANTIGRAVITY";
                grp.IsStale = false;
                grp.FetchedAtUtc = DateTime.UtcNow;

                foreach (object gObj in groups)
                {
                    Dictionary<string, object> g = gObj as Dictionary<string, object>;
                    ArrayList buckets = g != null && g.ContainsKey("buckets") ? g["buckets"] as ArrayList : null;
                    if (buckets == null) continue;

                    foreach (object bObj in buckets)
                    {
                        Dictionary<string, object> b = bObj as Dictionary<string, object>;
                        if (b == null) continue;
                        string id = GetString(b, "id");
                        double remFrac = GetDouble(b, "remaining_fraction");
                        double usedPct = Math.Max(0.0, Math.Min(100.0, (1.0 - remFrac) * 100.0));
                        DateTime? resetsUtc = ParseIsoUtc(GetString(b, "reset_time"));

                        QuotaWindowItem item = new QuotaWindowItem();
                        item.ProviderId = "antigravity";
                        item.WindowId = id;
                        if (id == "gemini-5h") item.Label = "Gemini 5h";
                        else if (id == "gemini-weekly") item.Label = "Gemini 7d";
                        else if (id == "3p-5h") item.Label = "Claude 5h";
                        else if (id == "3p-weekly") item.Label = "Claude 7d";
                        else item.Label = id;
                        item.UsedPct = usedPct;
                        item.ResetsAtUtc = resetsUtc;
                        item.IsStale = false;
                        grp.Items.Add(item);
                    }
                }

                grp.Items.Sort(delegate(QuotaWindowItem x, QuotaWindowItem y)
                {
                    return WindowRank(x.WindowId).CompareTo(WindowRank(y.WindowId));
                });

                return grp.Items.Count > 0 ? grp : null;
            }
            catch
            {
                return null;
            }
        }

        public static List<Tuple<string, string, string>> DiscoverCodexAccounts()
        {
            // Returns (providerId, codexHomeDir, labelPrefix)
            List<Tuple<string, string, string>> list = new List<Tuple<string, string, string>>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            string mainDir = System.IO.Path.Combine(home, ".codex");
            List<string> extraDirs = new List<string>();
            try
            {
                foreach (string d in Directory.GetDirectories(home, ".codex-*"))
                {
                    if (File.Exists(System.IO.Path.Combine(d, "auth.json")))
                    {
                        extraDirs.Add(d);
                    }
                }
                extraDirs.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }

            bool multi = extraDirs.Count > 0;
            if (File.Exists(System.IO.Path.Combine(mainDir, "auth.json")))
            {
                list.Add(Tuple.Create("codex", mainDir, multi ? "Codex B" : "Codex"));
            }

            foreach (string d in extraDirs)
            {
                string folderName = System.IO.Path.GetFileName(d); // e.g. .codex-personal
                string suffix = folderName.Length > 7 ? folderName.Substring(7) : "2";
                string providerId = "codex-" + suffix.ToLowerInvariant();
                string prefix;
                if (string.Equals(suffix, "personal", StringComparison.OrdinalIgnoreCase))
                {
                    prefix = "Codex P";
                }
                else
                {
                    prefix = "Codex " + suffix;
                }
                list.Add(Tuple.Create(providerId, d, prefix));
            }
            return list;
        }

        public static List<ProviderGroup> FetchAllCodexLive()
        {
            List<Tuple<string, string, string>> accounts = DiscoverCodexAccounts();
            List<ProviderGroup> results = new List<ProviderGroup>();
            if (accounts.Count == 0) return results;

            List<Task<ProviderGroup>> tasks = new List<Task<ProviderGroup>>();
            foreach (Tuple<string, string, string> acc in accounts)
            {
                Tuple<string, string, string> captured = acc;
                tasks.Add(Task.Run(delegate { return FetchCodexLive(captured.Item1, captured.Item2, captured.Item3); }));
            }

            try { Task.WaitAll(tasks.ToArray(), 18000); } catch { }

            foreach (Task<ProviderGroup> t in tasks)
            {
                if (t.IsCompleted && !t.IsFaulted && t.Result != null && t.Result.Items.Count > 0)
                {
                    results.Add(t.Result);
                }
            }
            return results;
        }

        public static ProviderGroup FetchCodexLive(string providerId, string codexHome, string labelPrefix)
        {
            string codexExe = FindCodexExe();
            if (string.IsNullOrEmpty(codexExe)) return null;

            Process p = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = codexExe;
                psi.Arguments = "app-server";
                psi.WorkingDirectory = System.IO.Path.GetTempPath();
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                if (!string.IsNullOrEmpty(codexHome))
                {
                    psi.EnvironmentVariables["CODEX_HOME"] = codexHome;
                }

                p = Process.Start(psi);
                if (p == null) return null;

                p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"quotaglass\",\"version\":\"1.3\"},\"capabilities\":{}}}");
                p.StandardInput.Flush();
                Thread.Sleep(200);
                p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}");
                p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}");
                p.StandardInput.Flush();

                string respLine = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(12);
                while (DateTime.UtcNow < deadline)
                {
                    Task<string> lineTask = p.StandardOutput.ReadLineAsync();
                    int remainingMs = (int)Math.Max(50, (deadline - DateTime.UtcNow).TotalMilliseconds);
                    if (!lineTask.Wait(remainingMs)) break;
                    string line = lineTask.Result;
                    if (line == null) break;
                    line = line.Trim();
                    if (line.Length < 10 || line[0] != '{') continue;
                    if (line.IndexOf("\"id\":2", StringComparison.Ordinal) >= 0 || line.IndexOf("\"id\": 2", StringComparison.Ordinal) >= 0)
                    {
                        respLine = line;
                        break;
                    }
                }

                if (string.IsNullOrEmpty(respLine)) return null;

                Dictionary<string, object> msg = Json.Deserialize<Dictionary<string, object>>(respLine);
                Dictionary<string, object> result = GetDict(msg, "result");
                Dictionary<string, object> rl = GetDict(result, "rateLimits");
                Dictionary<string, object> primary = GetDict(rl, "primary");
                Dictionary<string, object> secondary = GetDict(rl, "secondary");
                if (primary == null && secondary == null) return null;

                ProviderGroup grp = new ProviderGroup();
                grp.ProviderId = providerId;
                grp.DisplayTitle = labelPrefix.ToUpperInvariant();
                grp.IsStale = false;
                grp.FetchedAtUtc = DateTime.UtcNow;

                bool hasBoth = (primary != null && secondary != null);
                if (primary != null)
                {
                    QuotaWindowItem it = ParseCodexWindow(providerId, labelPrefix, primary, hasBoth, "primary");
                    if (it != null) grp.Items.Add(it);
                }
                if (secondary != null)
                {
                    QuotaWindowItem it = ParseCodexWindow(providerId, labelPrefix, secondary, hasBoth, "secondary");
                    if (it != null) grp.Items.Add(it);
                }

                grp.Items.Sort(delegate(QuotaWindowItem x, QuotaWindowItem y)
                {
                    return WindowRank(x.WindowId).CompareTo(WindowRank(y.WindowId));
                });

                return grp.Items.Count > 0 ? grp : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (p != null)
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    try { p.Dispose(); } catch { }
                }
            }
        }

        private static QuotaWindowItem ParseCodexWindow(string providerId, string labelPrefix, Dictionary<string, object> winObj, bool showWindowSuffix, string fallbackId)
        {
            if (winObj == null || !winObj.ContainsKey("usedPercent") || winObj["usedPercent"] == null) return null;
            double usedPct = Math.Max(0.0, Math.Min(100.0, GetDouble(winObj, "usedPercent")));
            double mins = GetDouble(winObj, "windowDurationMins");

            DateTime? resetsUtc = null;
            if (winObj.ContainsKey("resetsAt") && winObj["resetsAt"] != null)
            {
                double epoch = GetDouble(winObj, "resetsAt");
                if (epoch > 1000000000.0)
                {
                    resetsUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(epoch);
                }
            }

            string wid = fallbackId;
            string winTag = "";
            if (mins > 0 && mins <= 360)
            {
                wid = "5h";
                winTag = "5h";
            }
            else if (mins >= 1440)
            {
                wid = "7d";
                winTag = "7d";
            }

            QuotaWindowItem item = new QuotaWindowItem();
            item.ProviderId = providerId;
            item.WindowId = wid;
            item.Label = (showWindowSuffix && !string.IsNullOrEmpty(winTag)) ? (labelPrefix + " " + winTag) : labelPrefix;
            item.UsedPct = usedPct;
            item.ResetsAtUtc = resetsUtc;
            item.IsStale = false;
            return item;
        }

        public static void SaveLiveCache(string liveCachePath, List<ProviderGroup> groups)
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(liveCachePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                Dictionary<string, object> providers = new Dictionary<string, object>();
                foreach (ProviderGroup g in groups)
                {
                    List<Dictionary<string, object>> wins = new List<Dictionary<string, object>>();
                    foreach (QuotaWindowItem it in g.Items)
                    {
                        Dictionary<string, object> w = new Dictionary<string, object>();
                        w["id"] = it.WindowId;
                        w["label"] = it.Label;
                        w["used_pct"] = it.UsedPct;
                        w["resets_at"] = it.ResetsAtUtc.HasValue ? it.ResetsAtUtc.Value.ToString("o") : null;
                        wins.Add(w);
                    }
                    Dictionary<string, object> pObj = new Dictionary<string, object>();
                    pObj["provider_id"] = g.ProviderId;
                    pObj["display_name"] = g.DisplayTitle;
                    pObj["stale"] = g.IsStale;
                    pObj["fetched_at"] = g.FetchedAtUtc.HasValue ? g.FetchedAtUtc.Value.ToString("o") : DateTime.UtcNow.ToString("o");
                    pObj["windows"] = wins;
                    providers[g.ProviderId] = pObj;
                }

                Dictionary<string, object> root = new Dictionary<string, object>();
                root["providers"] = providers;
                string tmp = liveCachePath + ".tmp";
                File.WriteAllText(tmp, Json.Serialize(root), new UTF8Encoding(false));
                if (File.Exists(liveCachePath)) File.Delete(liveCachePath);
                File.Move(tmp, liveCachePath);
            }
            catch { }
        }

        private static int WindowRank(string id)
        {
            if (id == "gemini-5h") return 0;
            if (id == "gemini-weekly") return 1;
            if (id == "3p-5h") return 2;
            if (id == "3p-weekly") return 3;
            if (id == "5h") return 4;
            if (id == "7d") return 5;
            return 10;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString();
        }

        private static double GetDouble(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0.0;
            try { return Convert.ToDouble(d[key]); } catch { return 0.0; }
        }

        private static DateTime? ParseIsoUtc(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return null;
            DateTimeOffset dto;
            if (DateTimeOffset.TryParse(iso, out dto)) return dto.UtcDateTime;
            return null;
        }
    }

    public static class Program
    {
        private static Mutex _mutex;

        [STAThread]
        public static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && string.Equals(args[0], "--fetch-only", StringComparison.OrdinalIgnoreCase))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string livePath = System.IO.Path.Combine(home, ".quota-glass", "live-cache.json");
                List<ProviderGroup> groups = new List<ProviderGroup>();
                Task<ProviderGroup> tAgy = Task.Run(delegate { return DirectQuotaFetcher.FetchAntigravityLive(); });
                Task<List<ProviderGroup>> tCodex = Task.Run(delegate { return DirectQuotaFetcher.FetchAllCodexLive(); });
                Task.WaitAll(new Task[] { tAgy, tCodex }, 25000);
                if (tAgy.IsCompleted && !tAgy.IsFaulted && tAgy.Result != null) groups.Add(tAgy.Result);
                if (tCodex.IsCompleted && !tCodex.IsFaulted && tCodex.Result != null) groups.AddRange(tCodex.Result);
                DirectQuotaFetcher.SaveLiveCache(livePath, groups);
                return;
            }

            bool createdNew;
            _mutex = new Mutex(true, @"Local\QuotaGlass_SingleInstance_v1", out createdNew);
            if (!createdNew)
            {
                return;
            }

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            MainWindow win = new MainWindow();
            app.MainWindow = win;
            win.Show();
            app.Run();

            GC.KeepAlive(_mutex);
        }
    }
}
