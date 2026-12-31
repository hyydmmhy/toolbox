using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using ToolboxApp.Utils;
using WinForms = System.Windows.Forms;

namespace ToolboxApp
{
    public partial class MainWindow : Window
    {
        // 页面工厂：按需创建页面
        private readonly Dictionary<string, Func<UserControl>> _pageFactories = new Dictionary<string, Func<UserControl>>();
        // 已创建的页面缓存
        private readonly Dictionary<string, UserControl> _pages = new Dictionary<string, UserControl>();

        // 三个分类的工具列表
        private readonly List<string> _commonTools = new List<string>();
        private readonly List<string> _otherTools = new List<string>();
        private readonly List<string> _systemTools = new List<string>();

        // 记住每个分类的选中索引
        private int _commonLastIndex;
        private int _otherLastIndex;
        private int _systemLastIndex;

        private string _currentCategory = "common";

        // 托盘图标
        private WinForms.NotifyIcon _notifyIcon;
        private WinForms.ToolStripMenuItem _autoStartMenuItem;
        private WinForms.Form _trayHelperForm;
        private Task _trayInitialization = Task.CompletedTask;
        private bool _trayInitializationFailed;
        private bool _exiting;

        private const string AutoStartRegistryKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "Toolbox";

        private bool _needCenterOnFirstShow = false;

        // 截图遮罩期间禁止主窗口被任何路径重新拉起（WPF 关闭回退/托盘/单实例唤起等）。
        private bool _captureHideActive;
        private bool _captureHideMoved;
        private double _capturePrevOpacity;
        private double _capturePrevLeft;
        private double _capturePrevTop;

        internal bool IsCaptureHideActive => _captureHideActive;

        internal void EnterCaptureHide()
        {
            if (_captureHideActive) return;
            _captureHideActive = true;
            // 即使被别的路径强行显示，也让它不可见、不在屏幕内、不接收鼠标，不会进入截图画面也不会挡住选区。
            _capturePrevOpacity = Opacity;
            Opacity = 0;
            IsHitTestVisible = false;
            _captureHideMoved = false;
            if (WindowState == WindowState.Normal && !double.IsNaN(Left) && !double.IsNaN(Top))
            {
                _capturePrevLeft = Left;
                _capturePrevTop = Top;
                _captureHideMoved = true;
                Left = -32000;
                Top = -32000;
            }
            Hide();
        }

        internal void ExitCaptureHide()
        {
            if (!_captureHideActive) return;
            _captureHideActive = false;
            if (_captureHideMoved)
            {
                Left = _capturePrevLeft;
                Top = _capturePrevTop;
                _captureHideMoved = false;
            }
            Opacity = _capturePrevOpacity;
            IsHitTestVisible = true;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            IntPtr previousForeground = GetForegroundWindow();
            bool wasVisible = IsVisible;
            bool activated = ShowActivated;
            try
            {
                if (!wasVisible)
                {
                    // WPF 不允许最大化窗口以非激活方式 Show，先显示再把焦点还给原前台窗口。
                    ShowActivated = WindowState == WindowState.Maximized ? activated : false;
                    Show();
                }
            }
            catch (InvalidOperationException)
            {
                ShowActivated = true;
                Show();
            }
            finally { ShowActivated = activated; }
            // 抑制期间若有 Show 被拦截，WPF 状态与 HWND 可能不同步，这里兜底显示且不抢焦点。
            if (hwnd != IntPtr.Zero && !IsWindowVisible(hwnd))
                ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */);
            if (!wasVisible && WindowState == WindowState.Maximized &&
                previousForeground != IntPtr.Zero && previousForeground != hwnd && IsWindow(previousForeground))
                SetForegroundWindow(previousForeground);
        }

        private IntPtr CaptureHideWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 截图遮罩期间若主窗口被任何路径重新显示（WPF 激活回退、托盘唤起等），
            // 在消息泵里立即重新隐藏，保证「隐藏主窗口」期间主窗口不会拉起抢焦点。
            // 用 WM_WINDOWPOSCHANGED：最大化等显示路径不一定发 WM_SHOWWINDOW。
            if (_captureHideActive && message == 0x0047 /* WM_WINDOWPOSCHANGED */ && IsWindowVisible(hwnd))
                Dispatcher.BeginInvoke(new Action(() => { if (_captureHideActive) Hide(); }));
            return IntPtr.Zero;
        }

        internal ScreenshotOcrController ScreenshotOcr { get; }
        internal bool IsScreenshotCaptureBusy =>
            _pages.TryGetValue("截图工具", out var page) &&
            page is Views.Other.ScreenshotPage screenshots && (screenshots.IsCapturing || screenshots.IsEditingShortcut);

        public MainWindow()
        {
            InitializeComponent();
            ThemeManager.AttachWindow(this);
            ThemeManager.ThemeChanged += OnThemeChanged;
            ScreenshotOcr = new ScreenshotOcrController(this);
            ScreenshotOcr.NotificationRequested += ShowScreenshotOcrNotification;
            RegisterPages();
            LoadCategory("common");
            UpdateThemeButton();

            // 防止首次最大化时黑色闪烁
            SourceInitialized += (s, e) =>
            {
                ApplyWindowBackgroundBrush();
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(CaptureHideWndProc);
            };

            // 开机自启时标记首次打开需居中
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--minimized") >= 0)
                _needCenterOnFirstShow = true;
        }

        internal async void InitializeScreenshotOcr()
        {
            try { await ScreenshotOcr.InitializeAsync(); }
            catch (Exception ex) { ShowScreenshotOcrNotification("快捷键初始化失败：" + ex.Message); }
        }

        private async void ShowScreenshotOcrNotification(string message)
        {
            if (_exiting) return;
            try
            {
                await _trayInitialization;
                await DesktopUiThread.InvokeAsync(() =>
                {
                    if (!_exiting)
                        _notifyIcon?.ShowBalloonTip(3000, "截图工具", message, WinForms.ToolTipIcon.Info);
                });
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        internal Task InitializeTrayIcon()
        {
            return _trayInitialization = InitializeTrayIconAsync();
        }

        private async Task InitializeTrayIconAsync()
        {
            try { await DesktopUiThread.InvokeAsync(InitTrayIcon); }
            catch (Exception ex)
            {
                _trayInitializationFailed = true;
                ThemedMessageBox.Show($"托盘图标初始化失败：{ex.Message}", "工具箱", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(int crColor);

        [DllImport("user32.dll", EntryPoint = "SetClassLongPtr")]
        private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        private WinForms.ContextMenuStrip _trayMenuStrip;

        /// <summary>
        /// 从程序集内嵌资源加载应用图标（csproj 里通过 <Resource Include="Resources\icons\**" /> 编进 g.resources）。
        /// 兜底：如果内嵌资源找不到（例如图标文件被移除），返回默认应用图标，保证托盘上仍有占位图形。
        /// </summary>
        private static System.Drawing.Icon LoadAppIcon()
        {
            // WPF 把 <Resource> 项编进 g.resources 里的条目「根命名空间小写 + 相对路径」，
            // 例如 Toolbox.Resources.icons.Toolbox.ico 在 g.resources 里实际是 resources/icons/toolbox.ico。
            // GetManifestResourceStream 拿不到这些条目，必须用 ResourceReader 从 g.resources 里读。
            try
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly();

                // 先试直接的资源名（万一走了 LogicalName 的路线）
                foreach (var name in asm.GetManifestResourceNames())
                {
                    if (name.IndexOf(".ico", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    using (var stream = asm.GetManifestResourceStream(name))
                    {
                        if (stream == null) continue;
                        try { return new System.Drawing.Icon(stream); } catch { }
                    }
                }

                // 再从每个 .resources 里按 key 找 icon
                foreach (var res in asm.GetManifestResourceNames())
                {
                    if (!res.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var rs = asm.GetManifestResourceStream(res))
                    using (var reader = new System.Resources.ResourceReader(rs))
                    {
                        var enumerator = reader.GetEnumerator();
                        while (enumerator.MoveNext())
                        {
                            var key = enumerator.Key as string;
                            if (key == null) continue;
                            if (key.IndexOf(".ico", StringComparison.OrdinalIgnoreCase) < 0) continue;

                            var value = enumerator.Value;
                            Stream source = null;
                            if (value is byte[] bytes)
                                source = new MemoryStream(bytes, false);
                            else if (value is Stream s)
                                source = s;
                            if (source == null) continue;

                            try
                            {
                                // 复制一份脱离 ResourceReader 生命周期
                                using (var ms = new MemoryStream())
                                {
                                    source.CopyTo(ms);
                                    ms.Position = 0;
                                    try { return new System.Drawing.Icon(ms); } catch { }
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { /* 内嵌资源读取失败时走兜底 */ }

            try { return System.Drawing.SystemIcons.Application; }
            catch { return null; }
        }

        private void OnThemeChanged()
        {
            if (Dispatcher.CheckAccess()) ApplyThemeChange();
            else if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(ApplyThemeChange));
        }

        private void ApplyThemeChange()
        {
            UpdateThemeButton();
            ApplyWindowBackgroundBrush();
            ApplyTrayTheme();
        }

        private void UpdateThemeButton()
        {
            BtnTheme.IsChecked = ThemeManager.IsDark;
            BtnTheme.Content = ThemeManager.IsDark ? "☀ 浅色" : "🌙 深色";
            BtnTheme.ToolTip = ThemeManager.IsDark ? "切换到浅色主题" : "切换到深色主题";
        }

        private void BtnTheme_Click(object sender, RoutedEventArgs e)
        {
            ThemeManager.SetTheme(BtnTheme.IsChecked == true ? AppTheme.Dark : AppTheme.Light);
        }

        private void ApplyWindowBackgroundBrush()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var bg = ThemeManager.GetDrawingColor("ThemeBackgroundBrush");
            var hBrush = CreateSolidBrush((bg.R << 16) | (bg.G << 8) | bg.B);
            SetClassLongPtr(hwnd, -10 /* GCL_HBRBACKGROUND */, hBrush);
        }

        private void ApplyTrayTheme()
        {
            if (_trayMenuStrip == null) return;
            if (_trayMenuStrip.Visible) _trayMenuStrip.Close();
            _trayMenuStrip.BackColor = ThemeManager.GetDrawingColor("ThemeMenuBackgroundBrush");
            _trayMenuStrip.ForeColor = ThemeManager.GetDrawingColor("ThemeTextBrush");
            foreach (WinForms.ToolStripItem item in _trayMenuStrip.Items)
            {
                if (item is WinForms.ToolStripMenuItem menuItem) menuItem.ForeColor = _trayMenuStrip.ForeColor;
            }
            _trayMenuStrip.Invalidate();
        }

        private void InitTrayIcon()
        {
            _notifyIcon = new WinForms.NotifyIcon();

            // 加载图标：图标已内嵌为程序集资源（csproj 里是 <Resource>），
            // 单文件/多文件发布后输出目录里不再有散文件，只能从程序集里读。
            _notifyIcon.Icon = LoadAppIcon();

            _notifyIcon.Text = "工具箱";

            // 双击托盘图标显示窗口
            _notifyIcon.DoubleClick += (s, e) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));

            // 右键菜单
            _trayMenuStrip = new RoundedContextMenuStrip();
            _trayMenuStrip.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);
            _trayMenuStrip.ShowImageMargin = false;
            _trayMenuStrip.ShowCheckMargin = false;
            _trayMenuStrip.Padding = new WinForms.Padding(2, 6, 2, 6);
            _trayMenuStrip.Renderer = new TrayMenuRenderer();

            var itemPad = new WinForms.Padding(12, 6, 28, 6);
            var showMenuItem = new WinForms.ToolStripMenuItem("       打开界面") { Padding = itemPad };
            showMenuItem.Click += (s, e) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));

            _autoStartMenuItem = new WinForms.ToolStripMenuItem() { Padding = itemPad };
            _autoStartMenuItem.Tag = IsAutoStartEnabled();
            UpdateAutoStartText();
            _autoStartMenuItem.Click += OnAutoStartClick;

            var separator = new WinForms.ToolStripSeparator();

            var exitMenuItem = new WinForms.ToolStripMenuItem("       退出程序") { Padding = itemPad };
            exitMenuItem.Click += OnExitClick;

            _trayMenuStrip.Items.Add(showMenuItem);
            _trayMenuStrip.Items.Add(_autoStartMenuItem);
            _trayMenuStrip.Items.Add(separator);
            _trayMenuStrip.Items.Add(exitMenuItem);
            ApplyTrayTheme();

            // 隐藏窗口用于托盘菜单焦点管理（解决：位置、自动关闭、任务栏、不拉起主窗口）
            _trayHelperForm = new WinForms.Form
            {
                FormBorderStyle = WinForms.FormBorderStyle.None,
                ShowInTaskbar = false,
                Size = System.Drawing.Size.Empty,
                Opacity = 0
            };
            _trayHelperForm.Show();
            _trayHelperForm.Hide();

            _notifyIcon.MouseUp += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Right)
                {
                    SetForegroundWindow(_trayHelperForm.Handle);
                    var pos = WinForms.Cursor.Position;
                    _trayMenuStrip.Show(pos, WinForms.ToolStripDropDownDirection.AboveRight);
                }
            };
            _notifyIcon.Visible = true;
        }

        private void ShowMainWindow()
        {
            // 截图遮罩期间忽略托盘唤起，避免主窗口被拉起挡住选区。
            if (_exiting || _captureHideActive) return;
            Show();
            ShowInTaskbar = true;
            WindowState = WindowState.Normal;
            if (_needCenterOnFirstShow)
            {
                _needCenterOnFirstShow = false;
                Left = (SystemParameters.WorkArea.Width - Width) / 2;
                Top = (SystemParameters.WorkArea.Height - Height) / 2;
            }
            Activate();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true;
            if (_trayInitializationFailed) ExitApplication();
            else Hide();
        }

        private void OnAutoStartClick(object sender, EventArgs e)
        {
            if (IsAutoStartEnabled())
            {
                RemoveAutoStart();
                _autoStartMenuItem.Tag = false;
            }
            else
            {
                SetAutoStart();
                _autoStartMenuItem.Tag = true;
            }
            UpdateAutoStartText();
        }

        private void UpdateAutoStartText()
        {
            bool on = _autoStartMenuItem.Tag is true;
            _autoStartMenuItem.Text = on ? "  ✓   开机自启" : "       开机自启";
        }

        private void OnExitClick(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(ExitApplication));
        }

        private async void ExitApplication()
        {
            if (_exiting) return;
            _exiting = true;
            try
            {
                if (_pages.TryGetValue("OCR识别", out var ocrPage) && ocrPage is Views.Other.OcrPage ocr)
                    ocr.CancelRecognition();
                await ScreenshotOcr.ShutdownAsync();
                await OcrService.ShutdownAsync();
                if (_pages.TryGetValue("截图工具", out var screenshotPage) && screenshotPage is Views.Other.ScreenshotPage screenshots)
                    screenshots.ReleaseScreenshot();
                await _trayInitialization;
                try
                {
                    await DesktopUiThread.InvokeAsync(() =>
                    {
                        if (_notifyIcon != null) _notifyIcon.Visible = false;
                    });
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                if (_pages.TryGetValue("开发依赖", out var dependenciesPage) &&
                    dependenciesPage is Views.SysTools.DevelopmentDependenciesPage developmentDependencies)
                    await developmentDependencies.ShutdownAsync();
                if (_pages.TryGetValue("实用工具", out var utilitiesPage) &&
                    utilitiesPage is Views.SysTools.DevelopmentDependenciesPage utilityDownloads)
                    await utilityDownloads.ShutdownAsync();
                if (_pages.TryGetValue("HTTP服务器", out var page) && page is Views.Common.HttpServerPage httpServer)
                    await httpServer.ShutdownAsync();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally
            {
                try { await SysMenu.SysMenuService.ShutdownAsync(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                try
                {
                    await DesktopUiThread.InvokeAsync(DisposeTrayIcon);
                    await DesktopUiThread.ShutdownAsync();
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                Application.Current.Shutdown();
            }
        }

        private void DisposeTrayIcon()
        {
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }
            _trayMenuStrip?.Dispose();
            _trayHelperForm?.Dispose();
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegistryKey, false))
                {
                    return key?.GetValue(AppName) != null;
                }
            }
            catch { return false; }
        }

        private void SetAutoStart()
        {
            try
            {
                var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegistryKey, true))
                {
                    key?.SetValue(AppName, $"\"{exePath}\" --minimized");
                }
            }
            catch { }
        }

        private void RemoveAutoStart()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AutoStartRegistryKey, true))
                {
                    key?.DeleteValue(AppName, false);
                }
            }
            catch { }
        }

        private void RegisterPages()
        {
            // 定义所有工具页面
            var allTools = new List<(string name, Func<UserControl> factory)>
            {
                ("文件签名检查", () => new Views.Common.SignatureCheckerPage()),
                ("时间戳转换", () => new Views.Common.TimestampPage()),
                ("Unicode 编码转换", () => new Views.Common.UnicodePage()),
                ("查看文件信息", () => new Views.Common.FileInfoPage()),
                ("查看文件属性", () => new Views.Common.FileAttrsPage()),
                ("查看目录大小", () => new Views.Common.DirectorySizePage()),
                ("JSON 格式化", () => new Views.Common.JsonFormatterPage()),
                ("二维码生成器", () => new Views.Common.QrCodePage()),
                ("HTTP服务器", () => new Views.Common.HttpServerPage()),
                ("翻译工具", () => new Views.Other.TranslatePage()),
                ("网络/IP", () => new Views.Other.NetworkPage()),
                ("cURL", () => new Views.Other.CurlPage()),
                ("截图工具", () => new Views.Other.ScreenshotPage()),
                ("OCR识别", () => new Views.Other.OcrPage()),
                ("图片信息查看", () => new Views.Other.ImageDecodeMemoryPage()),
                ("系统菜单", () => new Views.Other.ContextMenuPage()),
                ("日历计算", () => new Views.Other.CalendarPage()),
                ("内存优化", () => new Views.Other.MemoryOptimizePage()),
                ("软件图标删除", () => new Views.Other.IconNamespacePage()),
                ("文件解锁", () => new Views.Other.FileLockPage()),
                ("系统工具", () => new Views.SysTools.SystemToolsPage()),
                ("右键管理", () => new Views.SysTools.ShellContextMenuPage()),
                ("开发依赖", () => new Views.SysTools.DevelopmentDependenciesPage()),
                ("实用工具", () => new Views.SysTools.DevelopmentDependenciesPage(utilities: true)),
            };

            // 常用工具列表
            var commonSet = new HashSet<string>
            {
                "文件签名检查", "时间戳转换", "Unicode 编码转换",
                "查看文件信息", "查看文件属性",
                "查看目录大小", "JSON 格式化", "二维码生成器", "HTTP服务器"
            };

            foreach (var (name, factory) in allTools)
            {
                _pageFactories[name] = factory;

                if (name == "系统工具" || name == "右键管理" || name == "开发依赖" || name == "实用工具")
                    _systemTools.Add(name);
                else if (commonSet.Contains(name))
                    _commonTools.Add(name);
                else
                    _otherTools.Add(name);
            }
        }

        private void TabButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string category)
            {
                LoadCategory(category);
            }
        }

        private void LoadCategory(string category)
        {
            _currentCategory = category;
            List<string> tools;
            int lastIndex;

            switch (category)
            {
                case "common":
                    tools = _commonTools;
                    lastIndex = _commonLastIndex;
                    break;
                case "other":
                    tools = _otherTools;
                    lastIndex = _otherLastIndex;
                    break;
                case "system":
                    tools = _systemTools;
                    lastIndex = _systemLastIndex;
                    break;
                default:
                    return;
            }

            NavList.SelectionChanged -= NavList_SelectionChanged;
            NavList.Items.Clear();
            foreach (var name in tools)
            {
                NavList.Items.Add(name);
            }
            NavList.SelectionChanged += NavList_SelectionChanged;

            if (tools.Count > 0)
            {
                NavList.SelectedIndex = Math.Min(lastIndex, tools.Count - 1);
            }
        }

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NavList.SelectedItem is string pageName)
            {
                // 记住当前分类的选中索引
                switch (_currentCategory)
                {
                    case "common": _commonLastIndex = NavList.SelectedIndex; break;
                    case "other": _otherLastIndex = NavList.SelectedIndex; break;
                    case "system": _systemLastIndex = NavList.SelectedIndex; break;
                }

                ShowPage(pageName);
            }
        }

        private void ShowPage(string pageName)
        {
            if (!_pages.TryGetValue(pageName, out var page))
            {
                if (_pageFactories.TryGetValue(pageName, out var factory))
                {
                    try
                    {
                        page = factory();
                        _pages[pageName] = page;
                    }
                    catch (Exception ex)
                    {
                        page = new Views.PlaceholderPage($"{pageName} - 加载失败: {ex.Message}");
                    }
                }
            }

            if (page != null)
            {
                ContentArea.Content = page;
            }
        }

        private void BtnTopmost_Click(object sender, RoutedEventArgs e)
        {
            Topmost = BtnTopmost.IsChecked == true;
        }
    }

    /// <summary>
    /// 圆角右键菜单（去掉 WinForms 默认白色直角边框，添加阴影）
    /// </summary>
    internal class RoundedContextMenuStrip : WinForms.ContextMenuStrip
    {
        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int left, right, top, bottom; }

        private const int CS_DROPSHADOW = 0x00020000;
        private const int DWMWA_NCRENDERING_POLICY = 2;
        private const int DWMNCRP_ENABLED = 2;

        protected override WinForms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            var rgn = CreateRoundRectRgn(0, 0, Width, Height, 12, 12);
            SetWindowRgn(Handle, rgn, true);

            // DWM 阴影（四边均匀）
            int policy = DWMNCRP_ENABLED;
            DwmSetWindowAttribute(Handle, DWMWA_NCRENDERING_POLICY, ref policy, sizeof(int));
            var margins = new MARGINS { left = 1, right = 1, top = 1, bottom = 1 };
            DwmExtendFrameIntoClientArea(Handle, ref margins);
        }
    }

    /// <summary>
    /// 托盘菜单自定义渲染器 — Win11 圆角风格
    /// </summary>
    internal class TrayMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        public TrayMenuRenderer() : base(new TrayMenuColorTable()) { }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected)
            {
                var rc = new System.Drawing.Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                using (var path = RoundedRect(rc, 4))
                using (var brush = new System.Drawing.SolidBrush(ThemeManager.GetDrawingColor("ThemeMenuHoverBrush")))
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    e.Graphics.FillPath(brush, path);
                }
            }
        }

        protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
        {
            // 不绘制默认勾选框
        }

        protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
        {
            base.OnRenderItemText(e);

            // 如果是勾选的菜单项，在文字左侧绘制 ✓
            if (e.Item is WinForms.ToolStripMenuItem mi && mi.Checked)
            {
                int checkW = 10, checkH = 8;
                int x = 14;
                int y = (e.Item.Height - checkH) / 2;
                using (var pen = new System.Drawing.Pen(ThemeManager.GetDrawingColor("AccentBrush"), 1.8f))
                {
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    e.Graphics.DrawLines(pen, new[]
                    {
                        new System.Drawing.PointF(x, y + checkH * 0.5f),
                        new System.Drawing.PointF(x + checkW * 0.35f, y + checkH),
                        new System.Drawing.PointF(x + checkW, y),
                    });
                }
            }
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new System.Drawing.Pen(ThemeManager.GetDrawingColor("ThemeBorderBrush")))
                e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            // 绘制一圈浅灰细边框增加层次感
            var rc = new System.Drawing.Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            using (var pen = new System.Drawing.Pen(ThemeManager.GetDrawingColor("ThemeMenuBorderBrush")))
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.DrawRectangle(pen, rc);
            }
        }

        protected override void OnRenderToolStripBackground(WinForms.ToolStripRenderEventArgs e)
        {
            using (var brush = new System.Drawing.SolidBrush(ThemeManager.GetDrawingColor("ThemeMenuBackgroundBrush")))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(System.Drawing.Rectangle rc, int r)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            int d = r * 2;
            path.AddArc(rc.X, rc.Y, d, d, 180, 90);
            path.AddArc(rc.Right - d, rc.Y, d, d, 270, 90);
            path.AddArc(rc.Right - d, rc.Bottom - d, d, d, 0, 90);
            path.AddArc(rc.X, rc.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal class TrayMenuColorTable : WinForms.ProfessionalColorTable
    {
        private static System.Drawing.Color Background => ThemeManager.GetDrawingColor("ThemeMenuBackgroundBrush");
        private static System.Drawing.Color Border => ThemeManager.GetDrawingColor("ThemeBorderBrush");
        public override System.Drawing.Color MenuBorder => System.Drawing.Color.Transparent;
        public override System.Drawing.Color MenuItemSelected => System.Drawing.Color.Transparent;
        public override System.Drawing.Color MenuItemBorder => System.Drawing.Color.Transparent;
        public override System.Drawing.Color ToolStripDropDownBackground => Background;
        public override System.Drawing.Color ImageMarginGradientBegin => Background;
        public override System.Drawing.Color ImageMarginGradientMiddle => Background;
        public override System.Drawing.Color ImageMarginGradientEnd => Background;
        public override System.Drawing.Color SeparatorDark => Border;
        public override System.Drawing.Color SeparatorLight => System.Drawing.Color.Transparent;
        public override System.Drawing.Color CheckBackground => System.Drawing.Color.Transparent;
        public override System.Drawing.Color CheckSelectedBackground => System.Drawing.Color.Transparent;
        public override System.Drawing.Color CheckPressedBackground => System.Drawing.Color.Transparent;
    }
}
