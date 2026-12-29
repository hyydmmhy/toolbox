using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SysMenu;

namespace ToolboxApp.Views.Other
{
    public partial class ContextMenuPage : UserControl
    {
        private bool _busy;

        public ContextMenuPage()
        {
            InitializeComponent();
            UpdateUI();
            Loaded += async (sender, args) => await RefreshStateAsync();
        }

        private async Task RefreshStateAsync()
        {
            if (_busy) return;
            _busy = true;
            BtnToggle.IsEnabled = false;
            try
            {
                if (!SysMenuService.Initialization.IsCompleted)
                    TxtStatus.Text = "正在初始化…";
                await SysMenuService.Initialization;
                UpdateUI();
            }
            catch (Exception ex) { TxtStatus.Text = $"初始化失败：{ex.Message}"; }
            finally
            {
                _busy = false;
                BtnToggle.IsEnabled = true;
            }
        }

        private async void BtnToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            BtnToggle.IsEnabled = false;
            TxtStatus.Text = SysMenuService.IsRunning ? "正在停用…" : "正在启用…";
            try
            {
                await SysMenuService.ToggleAsync();
                UpdateUI();
            }
            catch (Exception ex) { TxtStatus.Text = $"操作失败：{ex.Message}"; }
            finally
            {
                _busy = false;
                BtnToggle.IsEnabled = true;
            }
        }

        private void UpdateUI()
        {
            var running = SysMenuService.IsRunning;
            BtnToggle.Content = running ? "停用" : "启用";
            TxtStatus.Text = running ? "运行中" : "已停止";
            StatusIndicator.Fill = running
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0x78, 0xD4))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x99, 0x99, 0x99));
        }
    }
}
