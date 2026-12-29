using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ToolboxApp.Utils;

namespace ToolboxApp.Views.Other
{
    public partial class IconNamespacePage : UserControl
    {
        private readonly ImageSource _pcIcon;
        private readonly ImageSource _sidebarIcon;
        private List<NamespaceIconItem> _pcItems = new List<NamespaceIconItem>();
        private List<NamespaceIconItem> _sidebarItems = new List<NamespaceIconItem>();
        private bool _busy;

        public IconNamespacePage()
        {
            InitializeComponent();
            _pcIcon = ShellIconLoader.LoadImage("imageres.dll,-109") ?? ShellIconLoader.LoadImage("shell32.dll,3");
            _sidebarIcon = ShellIconLoader.LoadImage("shell32.dll,3");
            HeaderIcon.Source = _pcIcon;
            Loaded += async (sender, args) => await ReloadAsync();
        }

        private List<NamespaceIconItem> CurrentItems =>
            (IconList.ItemsSource as List<NamespaceIconItem>) ?? new List<NamespaceIconItem>();

        private void ShowCurrentItems()
        {
            bool sidebar = TabSidebar.IsChecked == true;
            List<NamespaceIconItem> items = sidebar ? _sidebarItems : _pcItems;
            IconList.ItemsSource = items;
            EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            HeaderIcon.Source = sidebar ? _sidebarIcon : _pcIcon;
            HeaderTitle.Text = sidebar ? "资源管理器侧边栏" : "此电脑";
            HeaderDescription.Text = sidebar ? "显示在资源管理器左侧导航栏中的第三方软件图标" : "显示在「此电脑」中的第三方软件图标";
        }

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            ShowCurrentItems();
        }

        private async Task ReloadAsync()
        {
            if (_busy) return;
            _busy = true;
            UpdateBusyState();
            try
            {
                await RefreshListCoreAsync();
            }
            catch (Exception ex)
            {
                ShowStatus("读取图标列表失败：" + ex.Message, true);
            }
            finally
            {
                _busy = false;
                UpdateBusyState();
            }
        }

        private async Task RefreshListCoreAsync()
        {
            List<NamespaceIconEntry> thisPc = await Task.Run(() => NamespaceIconRegistry.ListThisPc());
            List<NamespaceIconEntry> sidebar = await Task.Run(() => NamespaceIconRegistry.ListSidebar());
            _pcItems = thisPc.Select(entry => new NamespaceIconItem(entry)).ToList();
            _sidebarItems = sidebar.Select(entry => new NamespaceIconItem(entry)).ToList();
            TabThisPc.Content = "此电脑（" + _pcItems.Count + "）";
            TabSidebar.Content = "资源管理器侧边栏（" + _sidebarItems.Count + "）";
            ShowCurrentItems();
        }

        private void UpdateBusyState()
        {
            BtnRefresh.IsEnabled = BtnRestartExplorer.IsEnabled = !_busy;
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => _ = ReloadAsync();

        private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (ThemedMessageBox.Show("重启资源管理器后桌面和任务栏会短暂消失再恢复，是否继续？", "软件图标删除",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _busy = true;
            UpdateBusyState();
            try
            {
                ShowStatus("正在重启资源管理器…", false);
                await Task.Run(() => ShellContextMenuRegistry.RestartExplorer());
                ShowStatus("资源管理器已重启", false);
            }
            catch (Exception ex)
            {
                ShowStatus("重启资源管理器失败：" + ex.Message, true);
                ThemedMessageBox.Show("重启资源管理器失败：" + ex.Message, "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _busy = false;
                UpdateBusyState();
            }
        }

        private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var item = IconList.SelectedItem as NamespaceIconItem;
            if (item == null)
            {
                ShowStatus("请先选择一个图标", true);
                return;
            }
            if (ThemedMessageBox.Show("确定要删除图标「" + item.DisplayName + "」吗？\r\n删除后需重启资源管理器生效，建议先备份。",
                    "软件图标删除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _busy = true;
            UpdateBusyState();
            try
            {
                await Task.Run(() => NamespaceIconRegistry.DeleteIcon(item.Entry));
                await RefreshListCoreAsync();
                ShowStatus("已删除「" + item.DisplayName + "」，重启资源管理器后生效", false);
            }
            catch (Exception ex)
            {
                ShowStatus("删除失败：" + ex.Message, true);
                ThemedMessageBox.Show("删除失败：" + ex.Message, "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _busy = false;
                UpdateBusyState();
            }
        }

        private async void DeleteAll_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            List<NamespaceIconItem> items = CurrentItems;
            if (items.Count == 0)
            {
                ShowStatus("当前列表没有可删除的图标", true);
                return;
            }
            if (ThemedMessageBox.Show("确定要删除当前列表中的全部 " + items.Count + " 个图标吗？\r\n删除后需重启资源管理器生效，建议先备份。",
                    "软件图标删除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _busy = true;
            UpdateBusyState();
            try
            {
                ShowStatus("正在删除图标…", false);
                var errors = await Task.Run(() =>
                {
                    var listErrors = new List<string>();
                    foreach (NamespaceIconItem item in items)
                    {
                        try { NamespaceIconRegistry.DeleteIcon(item.Entry); }
                        catch (Exception ex) { listErrors.Add(item.DisplayName + "：" + ex.Message); }
                    }
                    return listErrors;
                });
                int successCount = items.Count - errors.Count;
                await RefreshListCoreAsync();
                if (errors.Count == 0)
                {
                    ShowStatus("已删除 " + successCount + " 个图标，重启资源管理器后生效", false);
                }
                else
                {
                    ShowStatus("删除完成：成功 " + successCount + " 个，失败 " + errors.Count + " 个", true);
                    ThemedMessageBox.Show("部分图标删除失败：\r\n\r\n" + string.Join("\r\n", errors),
                        "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowStatus("删除失败：" + ex.Message, true);
                ThemedMessageBox.Show("删除失败：" + ex.Message, "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _busy = false;
                UpdateBusyState();
            }
        }

        private async void BackupSelected_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var item = IconList.SelectedItem as NamespaceIconItem;
            if (item == null)
            {
                ShowStatus("请先选择一个图标", true);
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "备份图标注册表项",
                FileName = BackupFileName(item),
                Filter = "注册表文件 (*.reg)|*.reg|所有文件 (*.*)|*.*",
                DefaultExt = ".reg",
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dialog.ShowDialog() != true) return;
            _busy = true;
            UpdateBusyState();
            try
            {
                string path = dialog.FileName;
                await Task.Run(() =>
                {
                    string content = NamespaceIconRegistry.BackupIcon(item.Entry);
                    File.WriteAllText(path, content, Encoding.Unicode);
                });
                ShowStatus("已备份到：" + path, false);
            }
            catch (Exception ex)
            {
                ShowStatus("备份失败：" + ex.Message, true);
                ThemedMessageBox.Show("备份失败：" + ex.Message, "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _busy = false;
                UpdateBusyState();
            }
        }

        private async void BackupAll_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            List<NamespaceIconItem> items = CurrentItems;
            if (items.Count == 0)
            {
                ShowStatus("当前列表没有可备份的图标", true);
                return;
            }
            string folder;
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择备份保存目录",
                ShowNewFolderButton = true
            })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                folder = dialog.SelectedPath;
            }
            _busy = true;
            UpdateBusyState();
            try
            {
                var errors = await Task.Run(() =>
                {
                    var listErrors = new List<string>();
                    foreach (NamespaceIconItem item in items)
                    {
                        try
                        {
                            string content = NamespaceIconRegistry.BackupIcon(item.Entry);
                            string baseName = BackupFileBaseName(item);
                            string path = Path.Combine(folder, baseName + ".reg");
                            for (int suffix = 2; File.Exists(path); suffix++)
                                path = Path.Combine(folder, baseName + " (" + suffix + ").reg");
                            File.WriteAllText(path, content, Encoding.Unicode);
                        }
                        catch (Exception ex) { listErrors.Add(item.DisplayName + "：" + ex.Message); }
                    }
                    return listErrors;
                });
                int successCount = items.Count - errors.Count;
                if (errors.Count == 0)
                {
                    ShowStatus("已备份 " + successCount + " 个图标到：" + folder, false);
                }
                else
                {
                    ShowStatus("备份完成：成功 " + successCount + " 个，失败 " + errors.Count + " 个", true);
                    ThemedMessageBox.Show("部分图标备份失败：\r\n\r\n" + string.Join("\r\n", errors),
                        "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowStatus("备份失败：" + ex.Message, true);
                ThemedMessageBox.Show("备份失败：" + ex.Message, "软件图标删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _busy = false;
                UpdateBusyState();
            }
        }

        private static string BackupFileBaseName(NamespaceIconItem item)
        {
            return "恢复_" + NamespaceIconRegistry.SafeFileName(item.DisplayName) + "_[" + item.Entry.Source + "]图标";
        }

        private static string BackupFileName(NamespaceIconItem item) => BackupFileBaseName(item) + ".reg";

        private void ShowStatus(string text, bool error)
        {
            StatusText.Text = text;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, error ? "ThemeDangerBrush" : "ThemeTextSecondaryBrush");
            StatusText.Visibility = Visibility.Visible;
        }
    }

    internal sealed class NamespaceIconItem
    {
        internal NamespaceIconItem(NamespaceIconEntry entry)
        {
            Entry = entry;
            Icon = NamespaceIconRegistry.ResolveIcon(entry.SubKeyName);
        }

        internal NamespaceIconEntry Entry { get; }
        public string DisplayName => Entry.DisplayName;
        public string SubKeyName => Entry.SubKeyName;
        public string SourceTag => Entry.Source;
        public string RegistryPath => Entry.FullRegistryPath;
        public ImageSource Icon { get; }
    }
}
