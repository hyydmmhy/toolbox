using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ToolboxApp.Utils;
using Forms = System.Windows.Forms;

namespace ToolboxApp.Views.Common
{
    public partial class HttpServerPage : UserControl
    {
        private static readonly string DefaultRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HTTP");
        private ServerSession _session;
        private Task _transition = Task.CompletedTask;
        private bool _exiting;

        public HttpServerPage()
        {
            InitializeComponent();
            RootBox.Text = @"D:\http";
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog
            {
                Description = "选择要通过 HTTP 共享的目录",
                SelectedPath = RootBox.Text.Trim()
            })
            {
                if (dialog.ShowDialog() == Forms.DialogResult.OK) RootBox.Text = dialog.SelectedPath;
            }
        }

        private async void Toggle_Click(object sender, RoutedEventArgs e)
        {
            if (!_transition.IsCompleted || _exiting) return;
            if (_session != null)
            {
                await (_transition = StopAsync());
                return;
            }

            if (!int.TryParse(PortBox.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                AppendLog("请输入 1–65535 之间的 HTTP 端口号");
                return;
            }

            int httpsPort = 0;
            if (HttpsCheck.IsChecked == true &&
                (!int.TryParse(HttpsPortBox.Text.Trim(), out httpsPort) || httpsPort < 1 || httpsPort > 65535))
            {
                AppendLog("请输入 1–65535 之间的 HTTPS 端口号");
                return;
            }

            await (_transition = StartAsync(RootBox.Text.Trim(), port, httpsPort));
            if (_session != null) _ = MonitorAsync(_session);
        }

        private async Task StartAsync(string requestedDirectory, int port, int httpsPort)
        {
            UpdateControls("正在启动…");
            try
            {
                string root = await Task.Run(() => Directory.Exists(requestedDirectory)
                    ? Path.GetFullPath(requestedDirectory)
                    : Directory.CreateDirectory(DefaultRoot).FullName);
                RootBox.Text = root;
                if (!string.Equals(requestedDirectory, root, StringComparison.OrdinalIgnoreCase))
                    AppendLog($"共享目录已切换到 {root}");

                _session = await Task.Run(() => ServerSession.Start(root, port, httpsPort));
                PortBox.Text = _session.Http.Port.ToString();
                AddressBox.Text = _session.GetUrl("http", _session.Http.Port);
                if (port != _session.Http.Port)
                    AppendLog($"HTTP 端口 {port} 已被占用，已切换到 {_session.Http.Port}");
                AppendLog($"正在共享 {root}，HTTP 地址为 {AddressBox.Text}");
                if (_session.Https != null)
                {
                    HttpsPortBox.Text = _session.Https.Port.ToString();
                    HttpsAddressBox.Text = _session.GetUrl("https", _session.Https.Port);
                    if (httpsPort != _session.Https.Port)
                        AppendLog($"HTTPS 端口 {httpsPort} 已被占用，已切换到 {_session.Https.Port}");
                    AppendLog($"HTTPS 地址为 {HttpsAddressBox.Text}");
                    ShowTrustStatus(_session.Trusted);
                }
                if (_session.HttpsError != null)
                    AppendLog($"HTTPS 启动失败：{_session.HttpsError}");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                AppendLog("没有 HTTP 监听权限，请以管理员身份运行工具箱后重试");
            }
            catch (Exception ex)
            {
                AppendLog($"HTTP 服务出错：{ex.Message}");
            }
            finally { UpdateControls(); }
        }

        private async Task MonitorAsync(ServerSession session)
        {
            Task completed = await Task.WhenAny(session.Workers);
            if (_session == session)
            {
                if (completed.IsFaulted)
                    AppendLog($"服务器异常退出：{completed.Exception.GetBaseException().Message}");
                await (_transition = StopAsync());
            }
            try { await Task.WhenAll(session.Workers); }
            catch { /* 主动停止或已记录的监听错误。 */ }
        }

        private async Task StopAsync()
        {
            var session = _session;
            _session = null;
            UpdateControls("正在停止…");
            try
            {
                await Task.Run(session.Stop);
                AppendLog("服务器已停止");
            }
            catch (Exception ex)
            {
                AppendLog($"停止服务器时出错：{ex.Message}");
            }
            finally { UpdateControls(); }
        }

        internal async Task ShutdownAsync()
        {
            _exiting = true;
            await _transition;
            if (_session != null) await StopAsync();
        }

        private void UpdateControls(string busyStatus = null)
        {
            bool running = _session != null;
            bool editable = !running && busyStatus == null && !_exiting;
            RootBox.IsEnabled = BrowseButton.IsEnabled = PortBox.IsEnabled = HttpsCheck.IsEnabled = editable;
            HttpsPortBox.IsEnabled = editable && HttpsCheck.IsChecked == true;
            OpenButton.IsEnabled = CopyButton.IsEnabled = running && busyStatus == null;
            OpenHttpsButton.IsEnabled = CopyHttpsButton.IsEnabled = _session?.Https != null && busyStatus == null;
            CertificatePanel.Visibility = CopyHttpsButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            ToggleButton.IsEnabled = busyStatus == null && !_exiting;
            ToggleButton.Content = running ? "停止" : "启动";
            StatusText.Text = busyStatus ?? (running ? "运行中" : "已停止");
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, running && busyStatus == null ? "ThemeSuccessBrush" : "ThemeTextSecondaryBrush");
            if (!running)
            {
                AddressBox.Clear();
                HttpsAddressBox.Clear();
            }
        }

        private void HttpsCheck_Changed(object sender, RoutedEventArgs e)
        {
            HttpsPortBox.IsEnabled = HttpsCheck.IsChecked == true;
        }

        private static IPAddress GetLocalAddress()
        {
            try
            {
                var addresses = from adapter in NetworkInterface.GetAllNetworkInterfaces()
                                where adapter.OperationalStatus == OperationalStatus.Up &&
                                      adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                      adapter.Name.IndexOf("VMware", StringComparison.OrdinalIgnoreCase) < 0
                                let properties = adapter.GetIPProperties()
                                from item in properties.UnicastAddresses
                                where item.Address.AddressFamily == AddressFamily.InterNetwork
                                orderby properties.GatewayAddresses.Count > 0 descending
                                select item.Address;
                return addresses.FirstOrDefault() ?? IPAddress.Loopback;
            }
            catch (NetworkInformationException) { return IPAddress.Loopback; }
        }

        private async void Open_Click(object sender, RoutedEventArgs e)
        {
            if (!Uri.TryCreate(((Button)sender).CommandParameter as string, UriKind.Absolute, out var address) ||
                (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
                return;

            try
            {
                await Task.Run(() =>
                {
                    Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                });
            }
            catch (Exception ex)
            {
                AppendLog($"无法打开访问地址：{ex.Message}");
            }
        }

        private async void Copy_Click(object sender, RoutedEventArgs e)
        {
            string address = sender == CopyHttpsButton ? HttpsAddressBox.Text : AddressBox.Text;
            bool copied = await ClipboardHelper.SetTextAsync(address);
            AppendLog(copied ? "访问地址已复制" : "剪贴板被占用，可选中访问地址手动复制");
        }

        private async void Trust_Click(object sender, RoutedEventArgs e)
        {
            var session = _session;
            if (session?.Certificate == null || session.Trusted) return;
            TrustButton.IsEnabled = false;
            CertificateStatus.Text = "请在 Windows 提示中确认证书";
            try
            {
                session.Trusted = await Task.Run(() =>
                {
                    HttpServerCertificate.Trust(session.Certificate);
                    return HttpServerCertificate.IsTrusted(session.Certificate);
                });
                AppendLog(session.Trusted ? "当前用户已信任此 HTTPS 证书，可重新打开 HTTPS 地址" : "证书信任尚未完成");
            }
            catch (Exception ex) { AppendLog($"信任证书失败：{ex.Message}"); }
            finally
            {
                if (_session == session) ShowTrustStatus(session.Trusted);
            }
        }

        private void ShowTrustStatus(bool trusted)
        {
            TrustButton.IsEnabled = !trusted;
            CertificateStatus.Text = trusted ? "当前用户已信任证书" : "首次使用请信任证书";
        }

        private async void Export_Click(object sender, RoutedEventArgs e)
        {
            var certificate = _session?.Certificate;
            if (certificate == null) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "X.509 公共证书 (*.cer)|*.cer",
                FileName = "Toolbox-HTTPS.cer"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                await Task.Run(() => File.WriteAllBytes(dialog.FileName, certificate));
                AppendLog($"已导出公共证书。请在其他设备上将 {dialog.FileName} 导入受信任的证书存储");
            }
            catch (Exception ex) { AppendLog($"导出证书失败：{ex.Message}"); }
        }

        private void AppendLog(string message)
        {
            LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            LogBox.ScrollToEnd();
        }

        private sealed class ServerSession
        {
            public HttpFileServer Http { get; private set; }
            public HttpFileServer Https { get; private set; }
            public string HttpsError { get; private set; }
            public byte[] Certificate { get; private set; }
            public bool Trusted { get; set; }
            public Task[] Workers { get; private set; }
            private IPAddress _address;

            public static ServerSession Start(string root, int port, int httpsPort)
            {
                var session = new ServerSession { _address = GetLocalAddress(), Http = HttpFileServer.Start(root, port) };
                if (httpsPort != 0)
                {
                    try
                    {
                        using (var certificate = HttpServerCertificate.GetOrCreate(session._address))
                        {
                            session.Certificate = certificate.RawData;
                            session.Trusted = HttpServerCertificate.IsTrusted(session.Certificate);
                            session.Https = HttpFileServer.Start(root, httpsPort, certificate);
                        }
                    }
                    catch (Exception ex) { session.HttpsError = ex.Message; }
                }
                session.Workers = session.Https == null ? new[] { session.Http.RunAsync() }
                    : new[] { session.Http.RunAsync(), session.Https.RunAsync() };
                return session;
            }

            public string GetUrl(string scheme, int port) => new UriBuilder(scheme, _address.ToString(), port).Uri.AbsoluteUri;

            public void Stop()
            {
                try { Https?.Stop(); }
                finally { Http.Stop(); }
            }
        }
    }
}
