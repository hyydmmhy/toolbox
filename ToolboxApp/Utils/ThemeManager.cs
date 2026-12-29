using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ToolboxApp.Utils
{
    internal enum AppTheme
    {
        Light,
        Dark
    }

    // 浅色 / 深色主题：所有界面画刷集中在这里定义，切换时替换应用资源，DynamicResource 自动刷新。
    internal static class ThemeManager
    {
        private static readonly Dictionary<string, Color> LightPalette = new Dictionary<string, Color>
        {
            { "ThemeBackgroundBrush", Color.FromRgb(0xFF, 0xFF, 0xFF) },
            { "ThemeTopBarBrush", Color.FromRgb(0xFA, 0xFA, 0xFA) },
            { "ThemeSurfaceBrush", Color.FromRgb(0xFF, 0xFF, 0xFF) },
            { "ThemeSurfaceAltBrush", Color.FromRgb(0xF9, 0xF9, 0xF9) },
            { "ThemeBorderBrush", Color.FromRgb(0xE0, 0xE0, 0xE0) },
            { "ThemeSeparatorBrush", Color.FromRgb(0xEE, 0xEE, 0xEE) },
            { "ThemeTextBrush", Color.FromRgb(0x1A, 0x1A, 0x1A) },
            { "ThemeTextSecondaryBrush", Color.FromRgb(0x66, 0x66, 0x66) },
            { "ThemeTextMutedBrush", Color.FromRgb(0x88, 0x88, 0x88) },
            { "AccentBrush", Color.FromRgb(0x00, 0x78, 0xD4) },
            { "AccentLightBrush", Color.FromRgb(0xE8, 0xF0, 0xFE) },
            { "ThemeSelectedStrongBrush", Color.FromRgb(0xDA, 0xE8, 0xFC) },
            { "ThemeHoverBrush", Color.FromRgb(0xF0, 0xF0, 0xF0) },
            { "ThemeRowHoverBrush", Color.FromRgb(0xF7, 0xFA, 0xFF) },
            { "ThemePressedBrush", Color.FromRgb(0xE4, 0xE4, 0xE4) },
            { "ThemeButtonBackgroundBrush", Color.FromRgb(0xFB, 0xFB, 0xFB) },
            { "ThemeButtonBorderBrush", Color.FromRgb(0xD0, 0xD0, 0xD0) },
            { "ThemeButtonHoverBorderBrush", Color.FromRgb(0xB0, 0xB0, 0xB0) },
            { "ThemeInputBackgroundBrush", Color.FromRgb(0xFF, 0xFF, 0xFF) },
            { "ThemeInputBorderBrush", Color.FromRgb(0xD0, 0xD0, 0xD0) },
            { "ThemeInputReadOnlyBrush", Color.FromRgb(0xF9, 0xF9, 0xF9) },
            { "ThemeDangerBrush", Color.FromRgb(0xC4, 0x2B, 0x1C) },
            { "ThemeSuccessBrush", Color.FromRgb(0x00, 0xA8, 0x70) },
            { "ThemeWarningBrush", Color.FromRgb(0xB7, 0x79, 0x1F) },
            { "ThemeToggleOffBrush", Color.FromRgb(0xB0, 0xB0, 0xB0) },
            { "ThemeTagBackgroundBrush", Color.FromRgb(0xEE, 0xF3, 0xFA) },
            { "ThemeTagForegroundBrush", Color.FromRgb(0x4A, 0x6A, 0x8A) },
            { "ThemeDataGridHeaderBrush", Color.FromRgb(0xF5, 0xF6, 0xF8) },
            { "ThemeScrollThumbBrush", Color.FromRgb(0xC4, 0xC9, 0xD0) },
            { "ThemeScrollThumbHoverBrush", Color.FromRgb(0xA6, 0xAD, 0xB8) },
            { "ThemeMenuBackgroundBrush", Color.FromRgb(0xFC, 0xFC, 0xFD) },
            { "ThemeMenuBorderBrush", Color.FromRgb(0xD2, 0xD6, 0xDC) },
            { "ThemeMenuHoverBrush", Color.FromRgb(0xF0, 0xF2, 0xF5) },
            { "ThemeMenuDisabledBrush", Color.FromRgb(0xA6, 0xAA, 0xB0) },
            { "ThemeTooltipBackgroundBrush", Color.FromRgb(0xFF, 0xFF, 0xFF) },
            { "ThemeTooltipBorderBrush", Color.FromRgb(0xC8, 0xCD, 0xD4) },
            { "ThemeProgressTrackBrush", Color.FromRgb(0xE8, 0xEA, 0xED) },
            { "ThemeToolbarBackgroundBrush", Color.FromRgb(0xFC, 0xFC, 0xFD) },
            { "ThemeToolbarBorderBrush", Color.FromRgb(0xD7, 0xDD, 0xE5) },
            { "ThemeToolbarGlyphBrush", Color.FromRgb(0x33, 0x41, 0x55) },
            { "ThemeToolbarHoverBackgroundBrush", Color.FromRgb(0xE8, 0xF1, 0xFF) },
            { "ThemeToolbarHoverForegroundBrush", Color.FromRgb(0x16, 0x70, 0xD8) },
            { "ThemeToolbarPressedBackgroundBrush", Color.FromRgb(0xD9, 0xE9, 0xFF) },
            { "ThemeToolbarFocusBorderBrush", Color.FromRgb(0x75, 0xA9, 0xE3) },
            { "ThemeToolbarSpinnerBrush", Color.FromRgb(0x24, 0x74, 0xD8) },
            { "ThemeToolbarDangerBrush", Color.FromRgb(0xCF, 0x44, 0x44) },
            { "ThemeToolbarActiveBackgroundBrush", Color.FromRgb(0xE8, 0xF1, 0xFF) },
            { "ThemeToolbarActiveForegroundBrush", Color.FromRgb(0x16, 0x70, 0xD8) }
        };

        private static readonly Dictionary<string, Color> DarkPalette = new Dictionary<string, Color>
        {
            { "ThemeBackgroundBrush", Color.FromRgb(0x1E, 0x1F, 0x22) },
            { "ThemeTopBarBrush", Color.FromRgb(0x25, 0x27, 0x2B) },
            { "ThemeSurfaceBrush", Color.FromRgb(0x25, 0x27, 0x2B) },
            { "ThemeSurfaceAltBrush", Color.FromRgb(0x2C, 0x2F, 0x34) },
            { "ThemeBorderBrush", Color.FromRgb(0x3A, 0x3D, 0x42) },
            { "ThemeSeparatorBrush", Color.FromRgb(0x33, 0x36, 0x3B) },
            { "ThemeTextBrush", Color.FromRgb(0xE6, 0xE8, 0xEA) },
            { "ThemeTextSecondaryBrush", Color.FromRgb(0xA6, 0xAD, 0xB5) },
            { "ThemeTextMutedBrush", Color.FromRgb(0x7F, 0x87, 0x90) },
            { "AccentBrush", Color.FromRgb(0x4C, 0xA3, 0xF5) },
            { "AccentLightBrush", Color.FromRgb(0x26, 0x3D, 0x57) },
            { "ThemeSelectedStrongBrush", Color.FromRgb(0x2E, 0x46, 0x62) },
            { "ThemeHoverBrush", Color.FromRgb(0x33, 0x37, 0x3D) },
            { "ThemeRowHoverBrush", Color.FromRgb(0x2D, 0x31, 0x37) },
            { "ThemePressedBrush", Color.FromRgb(0x3C, 0x41, 0x49) },
            { "ThemeButtonBackgroundBrush", Color.FromRgb(0x2D, 0x30, 0x35) },
            { "ThemeButtonBorderBrush", Color.FromRgb(0x46, 0x4B, 0x53) },
            { "ThemeButtonHoverBorderBrush", Color.FromRgb(0x5A, 0x60, 0x6A) },
            { "ThemeInputBackgroundBrush", Color.FromRgb(0x1F, 0x21, 0x24) },
            { "ThemeInputBorderBrush", Color.FromRgb(0x43, 0x47, 0x4F) },
            { "ThemeInputReadOnlyBrush", Color.FromRgb(0x26, 0x29, 0x2D) },
            { "ThemeDangerBrush", Color.FromRgb(0xF4, 0x87, 0x71) },
            { "ThemeSuccessBrush", Color.FromRgb(0x3D, 0xD6, 0x8C) },
            { "ThemeWarningBrush", Color.FromRgb(0xF0, 0xB9, 0x5A) },
            { "ThemeToggleOffBrush", Color.FromRgb(0x5A, 0x60, 0x6A) },
            { "ThemeTagBackgroundBrush", Color.FromRgb(0x34, 0x3C, 0x48) },
            { "ThemeTagForegroundBrush", Color.FromRgb(0x9C, 0xB7, 0xD4) },
            { "ThemeDataGridHeaderBrush", Color.FromRgb(0x2C, 0x2F, 0x34) },
            { "ThemeScrollThumbBrush", Color.FromRgb(0x55, 0x5B, 0x64) },
            { "ThemeScrollThumbHoverBrush", Color.FromRgb(0x73, 0x7B, 0x86) },
            { "ThemeMenuBackgroundBrush", Color.FromRgb(0x2A, 0x2D, 0x31) },
            { "ThemeMenuBorderBrush", Color.FromRgb(0x44, 0x4A, 0x52) },
            { "ThemeMenuHoverBrush", Color.FromRgb(0x3A, 0x40, 0x48) },
            { "ThemeMenuDisabledBrush", Color.FromRgb(0x6E, 0x75, 0x7E) },
            { "ThemeTooltipBackgroundBrush", Color.FromRgb(0x33, 0x37, 0x3D) },
            { "ThemeTooltipBorderBrush", Color.FromRgb(0x4A, 0x50, 0x58) },
            { "ThemeProgressTrackBrush", Color.FromRgb(0x3A, 0x3E, 0x45) },
            { "ThemeToolbarBackgroundBrush", Color.FromRgb(0x2A, 0x2D, 0x31) },
            { "ThemeToolbarBorderBrush", Color.FromRgb(0x41, 0x46, 0x4E) },
            { "ThemeToolbarGlyphBrush", Color.FromRgb(0xD4, 0xD8, 0xDE) },
            { "ThemeToolbarHoverBackgroundBrush", Color.FromRgb(0x3A, 0x42, 0x50) },
            { "ThemeToolbarHoverForegroundBrush", Color.FromRgb(0x7C, 0xC0, 0xFF) },
            { "ThemeToolbarPressedBackgroundBrush", Color.FromRgb(0x45, 0x4E, 0x5C) },
            { "ThemeToolbarFocusBorderBrush", Color.FromRgb(0x5E, 0x9F, 0xE8) },
            { "ThemeToolbarSpinnerBrush", Color.FromRgb(0x6C, 0xB6, 0xFF) },
            { "ThemeToolbarDangerBrush", Color.FromRgb(0xF4, 0x87, 0x71) },
            { "ThemeToolbarActiveBackgroundBrush", Color.FromRgb(0x2E, 0x46, 0x62) },
            { "ThemeToolbarActiveForegroundBrush", Color.FromRgb(0x8C, 0xC7, 0xFF) }
        };

        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

        private const int GwlStyle = -16;
        private const int WsCaption = 0x00C00000;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;
        private const uint FrameRefreshFlags = SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        internal static AppTheme Current { get; private set; } = AppTheme.Light;
        internal static bool IsDark => Current == AppTheme.Dark;
        internal static event Action ThemeChanged;

        private static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Toolbox");
                return Path.Combine(dir, "theme.txt");
            }
        }

        internal static void Initialize()
        {
            AppTheme theme = AppTheme.Light;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string saved = File.ReadAllText(SettingsPath).Trim().ToLowerInvariant();
                    if (saved == "dark") theme = AppTheme.Dark;
                }
            }
            catch { }
            Current = theme;
            ApplyResources(theme);
        }

        internal static void Toggle() => SetTheme(IsDark ? AppTheme.Light : AppTheme.Dark);

        internal static void SetTheme(AppTheme theme)
        {
            if (theme == Current) return;
            Current = theme;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, theme == AppTheme.Dark ? "dark" : "light");
            }
            catch { }
            ApplyResources(theme);
            ThemeChanged?.Invoke();
            try
            {
                if (Application.Current != null)
                    foreach (Window window in Application.Current.Windows) ApplyWindowChrome(window);
            }
            catch { }
        }

        private static void ApplyResources(AppTheme theme)
        {
            ResourceDictionary resources = Application.Current?.Resources;
            if (resources == null) return;
            Dictionary<string, Color> palette = theme == AppTheme.Dark ? DarkPalette : LightPalette;
            foreach (KeyValuePair<string, Color> pair in palette)
            {
                var brush = new SolidColorBrush(pair.Value);
                brush.Freeze();
                resources[pair.Key] = brush;
            }
        }

        internal static Color GetColor(string key)
        {
            Color color;
            Dictionary<string, Color> palette = IsDark ? DarkPalette : LightPalette;
            if (palette.TryGetValue(key, out color)) return color;
            return Colors.Transparent;
        }

        internal static System.Drawing.Color GetDrawingColor(string key)
        {
            Color color = GetColor(key);
            return System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);
        }

        internal static void AttachWindow(Window window)
        {
            if (window == null) return;
            window.SourceInitialized += (sender, args) => ApplyWindowChrome(window);
        }

        internal static void ApplyWindowChrome(Window window)
        {
            if (window == null) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero) ApplyWindowChrome(hwnd);
            }
            catch { }
        }

        internal static void ApplyWindowChrome(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int dark = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));

                // Win10 下只改 DWM 属性不会立即重绘标题栏，要等窗口失去/获得焦点才变色。
                // 临时去掉再恢复 WS_CAPTION 触发非客户区重算，让标题栏当场跟随主题（普通/最大化都有效）。
                if (!IsWindowVisible(hwnd)) return;
                int style = GetWindowLong(hwnd, GwlStyle);
                if ((style & WsCaption) == WsCaption)
                {
                    SetWindowLong(hwnd, GwlStyle, style & ~WsCaption);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, FrameRefreshFlags);
                    SetWindowLong(hwnd, GwlStyle, style);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, FrameRefreshFlags);
                }
            }
            catch { }
        }
    }
}
