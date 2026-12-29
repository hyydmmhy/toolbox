using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ToolboxApp.Utils;
using Forms = System.Windows.Forms;

namespace ToolboxApp.Views.SysTools
{
    public partial class DevelopmentDependenciesPage : UserControl
    {
        private CancellationTokenSource _downloadCancellation;
        private Task _operation = Task.CompletedTask;
        private bool _catalogLoaded;
        private bool _busy;
        private bool _exiting;

        public DevelopmentDependenciesPage() : this(false) { }

        internal DevelopmentDependenciesPage(bool utilities)
        {
            InitializeComponent();
            FolderBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "Toolbox", utilities ? "Utilities" : "DevDependencies");
            Loaded += async (sender, args) =>
            {
                if (_busy || _exiting) return;
                if (!_catalogLoaded)
                    await (_operation = LoadCatalogAsync(utilities));
            };
            if (utilities)
            {
                ToolsHeading.Text = "Windows 实用工具";
                RuntimePackages.Visibility = Visibility.Collapsed;
            }
            FolderBox.TextChanged += (sender, args) =>
            {
                if (_busy) return;
                StatusText.Text = "";
                StatusText.ToolTip = null;
            };
        }

        private async Task LoadCatalogAsync(bool utilities)
        {
            UpdateControls(true);
            StatusText.Text = "正在加载工具…";
            StatusText.ToolTip = null;
            try
            {
                // 单文件首次加载 Newtonsoft.Json 和解析清单可能耗时，在后台完成。
                var catalog = await Task.Run(() => utilities
                    ? DevelopmentPackageDownloader.LoadUtilityCatalog()
                    : DevelopmentPackageDownloader.LoadCatalog());
                if (_exiting) return;
                PopulatePackageButtons(catalog, utilities);
                _catalogLoaded = true;
                StatusText.Text = "";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"工具列表加载失败：{ex.Message}";
            }
            finally { UpdateControls(false); }
        }

        private void PopulatePackageButtons(List<DevelopmentPackage> catalog, bool utilities)
        {
            VcPanel.Children.Clear();
            FrameworkPanel.Children.Clear();
            DevelopmentToolsPanel.Children.Clear();
            foreach (var package in catalog)
            {
                var button = new Button
                {
                    Content = package.Name,
                    Margin = new Thickness(4),
                    Tag = package,
                    ToolTip = utilities ? package.Description +
                        (string.IsNullOrEmpty(package.EntryPath) ? "" : Environment.NewLine + package.EntryPath) +
                        Environment.NewLine + package.Url : package.Url
                };
                button.Click += Package_Click;
                Panel panel;
                switch (package.Group)
                {
                    case "VC++":
                        panel = VcPanel;
                        break;
                    case ".NET Framework":
                        panel = FrameworkPanel;
                        break;
                    default:
                        panel = DevelopmentToolsPanel;
                        button.Width = utilities ? 220 : 180;
                        break;
                }
                panel.Children.Add(button);
            }
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog { SelectedPath = FolderBox.Text })
            {
                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                    FolderBox.Text = dialog.SelectedPath;
            }
        }

        private async void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _exiting) return;
            string folder = FolderBox.Text;
            await (_operation = RunFileActionAsync("正在打开下载目录…", () =>
            {
                string path = Directory.CreateDirectory(NormalizeDirectory(folder)).FullName;
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                return "已打开下载目录";
            }));
        }

        private async void Package_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _exiting) return;
            var package = (DevelopmentPackage)((Button)sender).Tag;
            StatusText.ToolTip = null;

            await (_operation = DownloadSelectedAsync(package));
        }

        private async Task DownloadSelectedAsync(DevelopmentPackage package)
        {
            string folder = FolderBox.Text;
            var cancellation = new CancellationTokenSource();
            _downloadCancellation = cancellation;
            UpdateControls(true);
            StatusText.Text = $"{package.Name} · 检查中…";
            StatusText.ToolTip = null;
            var speedTimer = Stopwatch.StartNew();
            long previousBytes = 0;
            double speed = 0;
            string mode = "下载中";
            IProgress<string> transferMode = new Progress<string>(value =>
            {
                if (_downloadCancellation == cancellation && !cancellation.IsCancellationRequested)
                {
                    mode = value switch
                    {
                        "4 连接加速" => "加速下载中",
                        "正在校验文件" => "校验中",
                        _ => "下载中"
                    };
                    StatusText.Text = $"{package.Name} · {mode}…";
                }
            });
            var progress = new Progress<(long Received, long? Total)>(value =>
            {
                if (_downloadCancellation != cancellation || cancellation.IsCancellationRequested) return;
                if (mode == "校验中") return;

                if (value.Received < previousBytes || value.Received == 0)
                {
                    previousBytes = value.Received;
                    speed = 0;
                    speedTimer.Restart();
                }
                else if (speedTimer.ElapsedMilliseconds >= 750)
                {
                    speed = (value.Received - previousBytes) / speedTimer.Elapsed.TotalSeconds;
                    previousBytes = value.Received;
                    speedTimer.Restart();
                }
                string amount = value.Total.HasValue && value.Total.Value > 0
                    ? $"{Math.Min(100, value.Received * 100.0 / value.Total.Value):0}%"
                    : FormatSize(value.Received);
                StatusText.Text = $"{package.Name} · {mode} {amount}" +
                    (speed > 0 ? $" · {FormatSize((long)speed)}/s" : "");
            });

            try
            {
                var result = await Task.Run(async () =>
                {
                    string path = Path.Combine(NormalizeDirectory(folder), package.FileName);
                    if (File.Exists(path))
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        try
                        {
                            DevelopmentInstaller.Verify(package, path);
                            cancellation.Token.ThrowIfCancellationRequested();
                            return (Path: path, Cached: true);
                        }
                        catch (InvalidDataException)
                        {
                            // 校验失败时重新下载清单中的文件，旧文件保留到新文件校验成功。
                            transferMode.Report("本地文件校验失败，正在下载");
                        }
                    }
                    await DevelopmentPackageDownloader.DownloadAsync(package, path, progress, cancellation.Token,
                        transferMode: transferMode);
                    return (Path: path, Cached: false);
                });
                cancellation.Token.ThrowIfCancellationRequested();
                bool archive = string.Equals(Path.GetExtension(result.Path), ".zip", StringComparison.OrdinalIgnoreCase);
                string destination = result.Path;
                if (archive)
                {
                    StatusText.Text = $"{package.Name} · 解压中…";
                    destination = await Task.Run(() => DownloadFileActions.ExtractArchive(result.Path, package.EntryPath, cancellation.Token, package.ArchiveCodePage));
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                CancelButton.IsEnabled = false;
                CancelButton.Visibility = Visibility.Collapsed;
                StatusText.Text = $"{package.Name} · 已就绪";
                StatusText.ToolTip = destination;
                if (!_exiting)
                {
                    try
                    {
                        await Task.Run(() =>
                        {
                            cancellation.Token.ThrowIfCancellationRequested();
                            DownloadFileActions.Reveal(destination);
                        });
                        StatusText.Text = archive ? $"{package.Name} · 已解压" : $"{package.Name} · 文件已定位";
                    }
                    catch (Exception ex) when (!cancellation.IsCancellationRequested)
                    {
                        StatusText.Text = $"{package.Name} · 定位失败：{ex.Message}";
                        StatusText.ToolTip = $"{destination}{Environment.NewLine}{ex.Message}";
                    }
                }
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                StatusText.Text = $"{package.Name} · 已取消";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"{package.Name} · 下载失败：{ex.Message}";
                StatusText.ToolTip = ex.Message;
            }
            finally
            {
                _downloadCancellation = null;
                cancellation.Dispose();
                UpdateControls(false);
            }
        }

        private async void Cancel_Click(object sender, RoutedEventArgs e)
        {
            CancelButton.IsEnabled = false;
            StatusText.Text = "正在取消下载…";
            await CancelDownloadAsync();
        }

        private Task CancelDownloadAsync()
        {
            var cancellation = _downloadCancellation;
            if (cancellation == null) return Task.CompletedTask;
            return Task.Run(() =>
            {
                try { cancellation.Cancel(); }
                catch (ObjectDisposedException) { }
            });
        }

        private async Task RunFileActionAsync(string pending, Func<string> action)
        {
            UpdateControls(true);
            StatusText.ToolTip = null;
            StatusText.Text = pending;
            try
            {
                StatusText.Text = await Task.Run(action);
            }
            catch (Exception ex) { StatusText.Text = $"操作失败：{ex.Message}"; }
            finally { UpdateControls(false); }
        }

        private void UpdateControls(bool busy)
        {
            _busy = busy;
            bool editable = !busy && !_exiting;
            FolderBox.IsEnabled = BrowseButton.IsEnabled = OpenFolderButton.IsEnabled = editable;
            VcPanel.IsEnabled = FrameworkPanel.IsEnabled = editable;
            DevelopmentToolsPanel.IsEnabled = editable;
            CancelButton.IsEnabled = busy && _downloadCancellation != null && !_exiting;
            CancelButton.Visibility = CancelButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string NormalizeDirectory(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("请选择下载目录");
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder.Trim()));
        }

        private static string FormatSize(long bytes) => $"{bytes / (1024.0 * 1024.0):0.00} MB";

        internal async Task ShutdownAsync()
        {
            _exiting = true;
            UpdateControls(_busy);
            await CancelDownloadAsync();
            await _operation;
        }
    }
}
