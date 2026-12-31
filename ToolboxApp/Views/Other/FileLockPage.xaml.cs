using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ToolboxApp.Utils;

namespace ToolboxApp.Views.Other
{
    public partial class FileLockPage : UserControl
    {
        private bool _busy;
        private List<FileLockItem> _items = new List<FileLockItem>();

        public FileLockPage()
        {
            InitializeComponent();
        }

        private void BrowseFileBtn_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择要检查的文件",
                Filter = "所有文件|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() == true)
            {
                PathBox.Text = dialog.FileName;
                _ = ScanAsync();
            }
        }

        private void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    PathBox.Text = dialog.SelectedPath;
                    _ = ScanAsync();
                }
            }
        }

        private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 资源管理器复制的文件是 CF_HDROP：按 Ctrl+V 直接填入并查询。
            if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if ((Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) != 0) return;
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList();
                    if (list.Count > 0)
                    {
                        e.Handled = true;
                        PathBox.Text = list[0];
                        _ = ScanAsync();
                    }
                }
            }
            catch { }
        }

        private void PathBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = ScanAsync();
            }
        }

        private async void ScanBtn_Click(object sender, RoutedEventArgs e) => await ScanAsync();

        private static (List<FileLockItem> Items, int Files, bool Truncated) Query(string path)
        {
            List<FileLockItem> items = FileLockInspector.Find(path, out int files, out bool truncated);
            return (items, files, truncated);
        }

        private async Task ScanAsync()
        {
            if (_busy) return;
            string path = PathBox.Text.Trim();
            if (string.IsNullOrEmpty(path))
            {
                StatusLabel.Content = "请输入或粘贴文件 / 目录路径";
                return;
            }
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                StatusLabel.Content = "路径不存在";
                ClearResult();
                return;
            }

            SetBusy(true);
            StatusLabel.Content = "正在查询占用...";
            try
            {
                var result = await Task.Run(() => Query(path));
                _items = result.Items;
                ResultGrid.ItemsSource = _items;
                UpdateKillButtons();

                string note = result.Truncated
                    ? $"（目录文件超过 {FileLockInspector.MaxFolderFiles} 个，仅检查前 {FileLockInspector.MaxFolderFiles} 个）"
                    : "";
                if (_items.Count == 0)
                    StatusLabel.Content = $"未发现占用进程（共检查 {result.Files} 个文件）{note}";
                else
                    StatusLabel.Content = $"发现 {_items.Count} 个占用进程（共检查 {result.Files} 个文件）{note}";
            }
            catch (Exception ex)
            {
                ClearResult();
                StatusLabel.Content = "查询失败: " + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void ClearResult()
        {
            _items = new List<FileLockItem>();
            ResultGrid.ItemsSource = _items;
            UpdateKillButtons();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            ScanBtn.IsEnabled = !busy;
            DeleteBtn.IsEnabled = !busy;
            if (busy)
            {
                KillSelectedBtn.IsEnabled = false;
                KillAllBtn.IsEnabled = false;
            }
            else
            {
                UpdateKillButtons();
            }
        }

        private async void UnlockDeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string path = PathBox.Text.Trim();
            if (string.IsNullOrEmpty(path))
            {
                StatusLabel.Content = "请输入或粘贴要删除的文件路径";
                return;
            }
            if (Directory.Exists(path))
            {
                ThemedMessageBox.Show("「解锁并删除」只支持单个文件；目录请先查看占用，结束占用进程后再手动删除。",
                    "文件解锁", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!File.Exists(path))
            {
                ClearResult();
                StatusLabel.Content = "文件不存在";
                return;
            }

            string name = Path.GetFileName(path);
            string confirm = $"确定删除文件「{name}」吗？\n\n" +
                "1. 先尝试直接删除；\n" +
                "2. 被占用时先尝试改名（原文件名立即释放），并安排重启后删除改名文件；\n" +
                "3. 改名也不行时结束可结束的占用进程后重试。";
            if (ThemedMessageBox.Show(confirm, "解锁并删除", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            SetBusy(true);
            StatusLabel.Content = "正在删除...";
            bool success;
            string message;
            try
            {
                var result = await Task.Run(() => FileLockInspector.UnlockAndDelete(path));
                success = result.Success;
                message = result.Message;
            }
            catch (Exception ex)
            {
                success = false;
                message = "删除失败: " + ex.Message;
            }
            finally
            {
                SetBusy(false);
            }
            ThemedMessageBox.Show(message, "文件解锁", MessageBoxButton.OK,
                success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            if (success)
            {
                ClearResult();
                StatusLabel.Content = "已处理完成";
            }
            else
            {
                await ScanAsync();
            }
        }

        private void UpdateKillButtons()
        {
            KillAllBtn.IsEnabled = !_busy && _items.Any(i => i.CanKill);
            KillSelectedBtn.IsEnabled = !_busy && SelectedItem != null && SelectedItem.CanKill;
        }

        private FileLockItem SelectedItem => ResultGrid.SelectedItem as FileLockItem;

        private void ResultGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateKillButtons();

        private async void KillSelectedBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = SelectedItem;
            if (item == null || _busy) return;
            if (!item.CanKill)
            {
                if (item.Pid == System.Diagnostics.Process.GetCurrentProcess().Id)
                    ThemedMessageBox.Show("这是工具箱自身的进程，不能在这里结束它。",
                        "文件解锁", MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    ThemedMessageBox.Show("该占用为服务或系统关键进程，不能在此直接结束，请在服务管理器中停止对应服务。",
                        "文件解锁", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string message = $"确定结束进程 {item.ProcessName}（PID {item.Pid}）吗？未保存的数据可能丢失。";
            if (item.Kind == "资源管理器")
                message += "\n\n结束资源管理器会关闭已打开的文件夹窗口，系统随后会自动重启它。";
            if (ThemedMessageBox.Show(message, "文件解锁", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            await KillAsync(new List<FileLockItem> { item });
        }

        private async void KillAllBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
            var targets = _items.Where(i => i.CanKill && i.Pid != selfPid).ToList();
            if (targets.Count == 0)
            {
                ThemedMessageBox.Show("没有可结束的占用进程（占用来自工具箱自身、服务或系统关键进程）。",
                    "文件解锁", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            int skipped = _items.Count - targets.Count;
            string message = $"确定结束全部 {targets.Count} 个占用进程吗？未保存的数据可能丢失。";
            if (skipped > 0)
                message += $"\n\n另有 {skipped} 个服务 / 系统关键进程将被跳过，需在服务管理器中停止。";
            if (ThemedMessageBox.Show(message, "文件解锁", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            await KillAsync(targets);
        }

        private async Task KillAsync(List<FileLockItem> targets)
        {
            SetBusy(true);
            StatusLabel.Content = "正在结束进程...";
            try
            {
                var failures = await Task.Run(() =>
                {
                    var failed = new List<string>();
                    int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                    foreach (var item in targets)
                    {
                        if (item.Pid == selfPid) continue;
                        if (!FileLockInspector.TryKill(item.Pid, out string error))
                            failed.Add($"{item.ProcessName}（PID {item.Pid}）：{error}");
                    }
                    return failed;
                });

                if (failures.Count > 0)
                {
                    ThemedMessageBox.Show("部分进程未能结束：\n" + string.Join("\n", failures.Take(8)) +
                        (failures.Count > 8 ? $"\n…… 等 {failures.Count} 个（可能需要以管理员身份运行）" : ""),
                        "文件解锁", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show("结束进程失败: " + ex.Message, "文件解锁", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
            await ScanAsync();
        }
    }
}
