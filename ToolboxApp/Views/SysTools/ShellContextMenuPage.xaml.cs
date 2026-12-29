using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ToolboxApp.Utils;

namespace ToolboxApp.Views.SysTools
{
    public partial class ShellContextMenuPage : UserControl
    {
        private static readonly Brush NormalStatusBrush = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66));
        private static readonly Brush ErrorStatusBrush = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
        private readonly List<ShellMenuGroupViewModel> _groups = new List<ShellMenuGroupViewModel>();
        private readonly List<ShellMenuItemViewModel> _items = new List<ShellMenuItemViewModel>();
        private bool _busy;

        public ShellContextMenuPage()
        {
            InitializeComponent();
            foreach (ShellContextMenuGroupDefinition group in ShellContextMenuRegistry.Groups)
            {
                var groupItems = new ObservableCollection<ShellMenuItemViewModel>();
                foreach (ShellContextMenuItemDefinition item in group.Items)
                {
                    var viewModel = new ShellMenuItemViewModel(item);
                    groupItems.Add(viewModel);
                    _items.Add(viewModel);
                }
                _groups.Add(new ShellMenuGroupViewModel(group, groupItems));
            }
            GroupsHost.ItemsSource = _groups;
            Win11Card.Visibility = WindowsVersion.IsWindows11OrLater ? Visibility.Visible : Visibility.Collapsed;
            Loaded += async (sender, args) => await RefreshStatesAsync();
        }

        private async Task RefreshStatesAsync()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                ShellMenuItemViewModel[] items = _items.ToArray();
                bool win11Supported = WindowsVersion.IsWindows11OrLater;
                bool[] states = await Task.Run(() =>
                {
                    var result = new bool[items.Length];
                    for (int index = 0; index < items.Length; index++)
                        result[index] = ShellContextMenuRegistry.IsEnabled(items[index].Definition);
                    return result;
                });
                for (int index = 0; index < items.Length; index++) items[index].IsEnabled = states[index];
                if (win11Supported)
                {
                    bool classic = await Task.Run(() => Win11ClassicMenu.IsEnabled);
                    Win11ClassicToggle.IsChecked = classic;
                }
                UpdateSummaries();
            }
            catch (Exception ex)
            {
                ShowStatus("读取右键菜单状态失败：" + ex.Message, true);
            }
            finally { _busy = false; }
        }

        private async void Win11ClassicToggle_Click(object sender, RoutedEventArgs e)
        {
            var toggle = sender as ToggleButton;
            if (toggle == null || !WindowsVersion.IsWindows11OrLater) return;
            if (_busy)
            {
                toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
                return;
            }
            bool enable = toggle.IsChecked == true;
            _busy = true;
            toggle.IsEnabled = false;
            ShowStatus((enable ? "正在开启" : "正在关闭") + " Win11 经典一级菜单…", false);
            try
            {
                await Task.Run(() => Win11ClassicMenu.SetEnabled(enable));
                ShowStatus((enable ? "已开启" : "已关闭") + " Win11 经典一级菜单", false);
                MessageBoxResult answer = MessageBox.Show(
                    "修改右键菜单样式需要重启资源管理器后生效，是否立即重启？\r\n（桌面和任务栏会短暂消失后恢复）",
                    "Win11 一级菜单", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Yes)
                {
                    ShowStatus("正在重启资源管理器…", false);
                    await Task.Run(() => ShellContextMenuRegistry.RestartExplorer());
                    ShowStatus("资源管理器已重启，请重新打开右键菜单验证", false);
                }
                else
                {
                    ShowStatus("已保存设置，重启资源管理器后生效", false);
                }
            }
            catch (Exception ex)
            {
                toggle.IsChecked = !enable;
                ShowStatus("操作失败：" + ex.Message, true);
                MessageBox.Show("修改 Win11 一级菜单失败：" + ex.Message, "右键管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                toggle.IsEnabled = true;
                _busy = false;
            }
        }

        private async void ItemToggle_Click(object sender, RoutedEventArgs e)
        {
            var toggle = sender as ToggleButton;
            var item = toggle?.DataContext as ShellMenuItemViewModel;
            if (item == null) return;
            if (_busy)
            {
                // 上一次注册表操作尚未完成时，撤销本次点击造成的开关位移。
                toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
                return;
            }
            bool enable = toggle.IsChecked == true;
            _busy = true;
            toggle.IsEnabled = false;
            ShowStatus((enable ? "正在启用「" : "正在停用「") + item.DisplayName + "」…", false);
            try
            {
                await Task.Run(() => ShellContextMenuRegistry.SetEnabled(item.Definition, enable));
                item.IsEnabled = enable;
                ShowStatus((enable ? "已启用「" : "已停用「") + item.DisplayName + "」，重新打开右键菜单即可生效", false);
            }
            catch (Exception ex)
            {
                item.IsEnabled = !enable;
                ShowStatus("操作失败：" + ex.Message, true);
                MessageBox.Show("修改右键菜单失败：" + ex.Message, "右键管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                toggle.IsEnabled = true;
                toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
                UpdateSummaries();
                _busy = false;
            }
        }

        private void UpdateSummaries()
        {
            foreach (ShellMenuGroupViewModel group in _groups) group.UpdateSummary();
        }

        private void ShowStatus(string text, bool error)
        {
            StatusText.Text = text;
            StatusText.Foreground = error ? ErrorStatusBrush : NormalStatusBrush;
            StatusText.Visibility = Visibility.Visible;
        }
    }

    internal sealed class ShellMenuGroupViewModel : INotifyPropertyChanged
    {
        public ShellMenuGroupViewModel(ShellContextMenuGroupDefinition group,
            ObservableCollection<ShellMenuItemViewModel> items)
        {
            Title = group.Title;
            Description = group.Description;
            Icon = ShellIconLoader.LoadImage(group.IconLocation);
            Items = items;
            UpdateSummary();
        }

        public string Title { get; }
        public string Description { get; }
        public ImageSource Icon { get; }
        public ObservableCollection<ShellMenuItemViewModel> Items { get; }
        public string Summary { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;

        public void UpdateSummary()
        {
            int enabled = 0;
            foreach (ShellMenuItemViewModel item in Items)
                if (item.IsEnabled) enabled++;
            Summary = $"已启用 {enabled} / {Items.Count}";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
        }
    }

    internal sealed class ShellMenuItemViewModel : INotifyPropertyChanged
    {
        private bool _isEnabled;

        public ShellMenuItemViewModel(ShellContextMenuItemDefinition definition)
        {
            Definition = definition;
            Icon = ShellIconLoader.LoadImage(definition.IconLocation);
        }

            public ShellContextMenuItemDefinition Definition { get; }
            public string DisplayName => Definition.DisplayName;
            public string Description => Definition.Description;
            public string RegistryHint
            {
                get
                {
                    var paths = new List<string>();
                    foreach (ShellContextMenuTarget target in Definition.Targets)
                        paths.Add("HKCR\\" + target.ParentPath + "\\" + Definition.KeyName);
                    return "注册表位置：" + string.Join("；", paths);
                }
            }
            public ImageSource Icon { get; }
        public event PropertyChangedEventHandler PropertyChanged;

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled == value) return;
                _isEnabled = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            }
        }
    }
}
