using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace ToolboxApp.Utils
{
    internal sealed class DevelopmentPackage
    {
        public string Group { get; set; }
        public string Name { get; set; }
        public string FileName { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public string Description { get; set; }
        public string EntryPath { get; set; }
        public int? ArchiveCodePage { get; set; }
        public string OfficialPage { get; set; }
    }

    internal static class DevelopmentPackageDownloader
    {
        private const int MaxParallelConnections = 4;
        private const long ParallelThreshold = 32L * 1024 * 1024;
        private static readonly Dictionary<string, string> CustomVcppFiles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "vcredist_v14_x86.exe", "vcredist_x86.exe" },
            { "vcredist_v14_x64.exe", "vcredist_x64.exe" },
            { "vcredist_2013_x86.exe", "vcredist_2013_x86.exe" },
            { "vcredist_2013_x64.exe", "vcredist_2013_x64.exe" },
            { "vcredist_2012_x86.exe", "vcredist_2012_x86.exe" },
            { "vcredist_2012_x64.exe", "vcredist_2012_x64.exe" },
            { "vcredist_2010_x86.exe", "vcredist_2010_x86.exe" },
            { "vcredist_2010_x64.exe", "vcredist_2010_x64.exe" },
            { "vcredist_2008_x86.exe", "vcredist_2008_x86.exe" },
            { "vcredist_2008_x64.exe", "vcredist_2008_x64.exe" },
            { "vcredist_2005_x86.exe", "vcredist_2005_x86.exe" },
            { "vcredist_2005_x64.exe", "vcredist_2005_x64.exe" }
        };
        private static readonly Dictionary<string, string> CustomDevelopmentFiles = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "jdk-8u361-windows-x64.exe", "JDK" },
            { "python-2.7.18.amd64.msi", "Python" },
            { "python-3.15.3-amd64.exe", "Python" },
            { "Git-2.56.1.2-64-bit.exe", "Git" }
        };
        private static readonly HashSet<string> CustomPackageFiles = new HashSet<string>(StringComparer.Ordinal)
        {
            "processhacker32.zip",
            "processhacker64.zip",
            "ContextMenuManager.exe",
            "DebugView.zip",
            "ResourceHacker.zip",
            "Spyxx.zip",
            "ProcessExplorer.zip",
            "Windbg32.zip",
            "Windbg64.zip",
            "OpenHashTab_Machine_x64.msi",
            "OpenHashTab_Machine_x86.msi",
            "Autoruns.zip",
            "Fiddler2.zip",
            "Fiddler4.zip",
            "7z2407.exe",
            "7z2407-x64.exe",
            "npp.8.6.9.Installer.exe",
            "npp.8.8.3.Installer.x64.exe",
            "Everything-1.4.1.1032.x64-Setup.exe",
            "Everything-1.4.1.1032.x86-Setup.exe",
            "SwitchHosts.zip",
            "winrar-x32-700scp.exe",
            "winrar-x64-700scp.exe",
            "Snipaste-2.11.3-x86.zip",
            "Snipaste-2.11.3-x64.zip",
            "SmartContextMenu.exe",
            "NDM_v1.3_CHS.exe",
            "网络切换netsetman_setup_540.exe",
            "MicrosoftEdgeSetup.exe",
            "ChromeSetup.exe",
            "LocalSend-1.18.2-android-arm64v8.apk",
            "LocalSend-1.18.2-windows-x86-64.zip"
        };

        public static List<DevelopmentPackage> LoadCatalog()
            => LoadCatalog("Toolbox.development_packages.json");

        public static List<DevelopmentPackage> LoadUtilityCatalog()
            => LoadCatalog("Toolbox.utility_packages.json");

        private static List<DevelopmentPackage> LoadCatalog(string resource)
        {
            using (var stream = typeof(DevelopmentPackageDownloader).Assembly.GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidOperationException("工具下载清单不存在");
                using (var reader = new StreamReader(stream))
                    return JsonConvert.DeserializeObject<List<DevelopmentPackage>>(reader.ReadToEnd());
            }
        }

        public static async Task DownloadAsync(DevelopmentPackage package, string targetPath,
            IProgress<(long Received, long? Total)> progress, CancellationToken cancellationToken,
            bool accelerateGitHub = true, string proxyAddress = null, IProgress<string> transferMode = null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
            string temporaryPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var handler = CreateHandler(proxyAddress))
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) })
                {
                    var result = await TransferAsync(client, package, temporaryPath, progress, cancellationToken,
                        accelerateGitHub, transferMode).ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();
                    if (result.Total.HasValue && result.Received != result.Total.Value)
                        throw new IOException("安装包下载不完整，请重新下载");
                    transferMode?.Report("正在校验文件");
                    DevelopmentInstaller.Verify(package, temporaryPath);
                    cancellationToken.ThrowIfCancellationRequested();
                    // 下载完成才替换旧文件，取消或异常时保留原来的安装包。
                    if (File.Exists(targetPath))
                        File.Replace(temporaryPath, targetPath, null);
                    else
                        File.Move(temporaryPath, targetPath);
                    progress.Report(result);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        private static async Task<(long Received, long? Total)> TransferAsync(HttpClient client,
            DevelopmentPackage package, string path, IProgress<(long Received, long? Total)> progress,
            CancellationToken cancellationToken, bool accelerateGitHub, IProgress<string> transferMode)
        {
            long? total;
            Uri parallelUrl = null;
            using (var response = await GetInstallerAsync(client, package, cancellationToken).ConfigureAwait(false))
            {
                total = response.Content.Headers.ContentLength;
                // 只对可校验的 GitHub 大文件使用并行分段。
                if (accelerateGitHub && new Uri(package.Url).Host == "github.com" &&
                    !string.IsNullOrEmpty(package.Sha256) && total >= ParallelThreshold &&
                    response.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase))
                {
                    parallelUrl = response.RequestMessage?.RequestUri;
                }
                if (parallelUrl == null)
                {
                    transferMode?.Report("单连接下载");
                    long received = await CopyResponseAsync(response, path, total,
                        CreateProgressReporter(progress, total), cancellationToken).ConfigureAwait(false);
                    return (received, total);
                }
            }

            try
            {
                transferMode?.Report("4 连接加速");
                await DownloadParallelAsync(client, package, parallelUrl, path, total.Value, progress,
                    cancellationToken).ConfigureAwait(false);
                return (total.Value, total);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                (ex is IOException || ex is HttpRequestException || ex is OperationCanceledException ||
                 ex is ObjectDisposedException))
            {
                // 服务器或代理不支持分段时，重新取完整响应。
                transferMode?.Report("已回退单连接");
                if (File.Exists(path)) File.Delete(path);
                using (var response = await GetInstallerAsync(client, package, cancellationToken).ConfigureAwait(false))
                {
                    total = response.Content.Headers.ContentLength;
                    long received = await CopyResponseAsync(response, path, total,
                        CreateProgressReporter(progress, total), cancellationToken).ConfigureAwait(false);
                    return (received, total);
                }
            }
        }

        private static HttpClientHandler CreateHandler(string proxyAddress)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                MaxConnectionsPerServer = MaxParallelConnections
            };
            if (string.IsNullOrWhiteSpace(proxyAddress)) return handler;

            string address = proxyAddress.Trim();
            if (!address.Contains("://")) address = "http://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var proxy) || proxy.Scheme != Uri.UriSchemeHttp ||
                string.IsNullOrEmpty(proxy.Host) || proxy.Port < 1 || !string.IsNullOrEmpty(proxy.UserInfo) ||
                proxy.AbsolutePath != "/" || !string.IsNullOrEmpty(proxy.Query) || !string.IsNullOrEmpty(proxy.Fragment))
            {
                handler.Dispose();
                throw new ArgumentException("请输入有效的 HTTP 代理地址，例如 127.0.0.1:7890");
            }

            handler.Proxy = new WebProxy(proxy, false);
            return handler;
        }

        private static Action<int> CreateProgressReporter(IProgress<(long Received, long? Total)> progress, long? total)
        {
            long received = 0;
            var timer = Stopwatch.StartNew();
            var sync = new object();
            progress.Report((0, total));
            return count =>
            {
                lock (sync)
                {
                    received += count;
                    if (timer.ElapsedMilliseconds < 150) return;
                    progress.Report((received, total));
                    timer.Restart();
                }
            };
        }

        private static async Task<long> CopyResponseAsync(HttpResponseMessage response, string path, long? expectedLength,
            Action<int> onBytesReceived, CancellationToken cancellationToken)
        {
            long received = 0;
            var buffer = new byte[65536];
            using (cancellationToken.Register(response.Dispose))
            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                buffer.Length, useAsync: true))
            {
                int count;
                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (expectedLength.HasValue && received + count > expectedLength.Value)
                        throw new IOException("服务器返回的文件长度超出预期");
                    await output.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
                    received += count;
                    onBytesReceived(count);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedLength.HasValue && received != expectedLength.Value)
                throw new IOException("安装包下载不完整，请重新下载");
            return received;
        }

        private static async Task DownloadParallelAsync(HttpClient client, DevelopmentPackage package, Uri url,
            string temporaryPath, long total, IProgress<(long Received, long? Total)> progress,
            CancellationToken cancellationToken)
        {
            var reporter = CreateProgressReporter(progress, total);
            var parts = Enumerable.Range(0, MaxParallelConnections).Select(i => temporaryPath + "." + i + ".part").ToArray();
            using (var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                try
                {
                    var tasks = parts.Select((part, index) =>
                    {
                        long start = total * index / parts.Length;
                        long end = total * (index + 1) / parts.Length - 1;
                        return DownloadPartAsync(client, package, url, part, start, end, total, reporter, linkedCancellation);
                    }).ToArray();
                    await Task.WhenAll(tasks).ConfigureAwait(false);

                    using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 65536, useAsync: true))
                    {
                        foreach (string part in parts)
                        {
                            using (var input = File.OpenRead(part))
                                await input.CopyToAsync(output, 65536, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    foreach (string part in parts)
                    {
                        if (File.Exists(part)) File.Delete(part);
                    }
                }
            }
        }

        private static async Task DownloadPartAsync(HttpClient client, DevelopmentPackage package, Uri url,
            string path, long start, long end, long total, Action<int> reporter, CancellationTokenSource cancellation)
        {
            try
            {
                using (var response = await GetInstallerAsync(client, package, cancellation.Token, url,
                    new RangeHeaderValue(start, end)).ConfigureAwait(false))
                {
                    var range = response.Content.Headers.ContentRange;
                    if (response.StatusCode != HttpStatusCode.PartialContent || range == null ||
                        range.From != start || range.To != end || range.Length != total)
                        throw new IOException("服务器没有返回正确的下载分段");

                    await CopyResponseAsync(response, path, end - start + 1, reporter, cancellation.Token)
                        .ConfigureAwait(false);
                }
            }
            catch
            {
                cancellation.Cancel();
                throw;
            }
        }

        private static async Task<HttpResponseMessage> GetInstallerAsync(HttpClient client, DevelopmentPackage package,
            CancellationToken cancellationToken, Uri url = null, RangeHeaderValue range = null)
        {
            url = url ?? new Uri(package.Url);
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                if (!IsAllowedUrl(package, url))
                    throw new HttpRequestException("安装包下载地址不在允许的来源中");

                HttpResponseMessage response;
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.Range = range;
                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken).ConfigureAwait(false);
                }
                int status = (int)response.StatusCode;
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                {
                    using (response)
                    {
                        if (response.Headers.Location == null) throw new HttpRequestException("下载地址重定向无效");
                        url = new Uri(url, response.Headers.Location);
                    }
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.OK ||
                    (range != null && response.StatusCode == HttpStatusCode.PartialContent)) return response;
                using (response)
                    throw new HttpRequestException($"安装包下载失败（HTTP {status}）");
            }
            throw new HttpRequestException("下载地址重定向次数过多");
        }

        private static bool IsAllowedUrl(DevelopmentPackage package, Uri url)
        {
            if (url.Host == "imgbed.2002202.xyz" &&
                (package.Group == "JDK" || package.Group == "Python" || package.Group == "Git"))
            {
                return url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
                    url.Query.Length == 0 && url.Fragment.Length == 0 && url.UserInfo.Length == 0 &&
                    !string.IsNullOrEmpty(package.Sha256) &&
                    CustomDevelopmentFiles.TryGetValue(package.FileName, out string group) && group == package.Group &&
                    url.AbsolutePath == "/file/software/" + Uri.EscapeDataString(package.FileName);
            }

            if (package.Group == "VC++" && url.Host == "imgbed.2002202.xyz")
            {
                // VC++ 镜像精确匹配对应文件，下载后继续按原流程校验微软数字签名。
                return url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort &&
                    url.Query.Length == 0 && url.Fragment.Length == 0 && url.UserInfo.Length == 0 &&
                    CustomVcppFiles.TryGetValue(package.FileName, out string file) &&
                    url.AbsolutePath == "/file/software/" + Uri.EscapeDataString(file);
            }

            if (url.Scheme == Uri.UriSchemeHttps && url.Host == "imgbed.2002202.xyz" &&
                url.IsDefaultPort && url.Query.Length == 0 && !string.IsNullOrEmpty(package.Sha256))
            {
                return url.AbsolutePath == "/file/software/" + Uri.EscapeDataString(package.FileName) &&
                    CustomPackageFiles.Contains(package.FileName);
            }

            if (url.Scheme != Uri.UriSchemeHttps) return false;
            switch (package.Group)
            {
                case "VC++":
                case ".NET Framework":
                    return url.Host == "aka.ms" || url.Host == "go.microsoft.com" ||
                        url.Host == "download.microsoft.com" || url.Host == "download.visualstudio.microsoft.com";
                case "JDK":
                    return (url.Host == "github.com" &&
                        url.AbsolutePath.StartsWith("/adoptium/temurin8-binaries/releases/download/", StringComparison.Ordinal)) ||
                        url.Host == "release-assets.githubusercontent.com";
                case "Python":
                    return url.Host == "www.python.org" && url.AbsolutePath.StartsWith("/ftp/python/", StringComparison.Ordinal);
                case "Git":
                    return (url.Host == "github.com" &&
                        url.AbsolutePath.StartsWith("/git-for-windows/git/releases/download/", StringComparison.Ordinal)) ||
                        url.Host == "release-assets.githubusercontent.com";
                case "Sysinternals":
                    return url.Host == "download.sysinternals.com" &&
                        (url.AbsolutePath.Equals("/files/ProcessExplorer.zip", StringComparison.OrdinalIgnoreCase) ||
                         url.AbsolutePath.Equals("/files/DebugView.zip", StringComparison.OrdinalIgnoreCase));
                case "Resource Hacker":
                    return url.Host == "www.angusj.com" && url.AbsolutePath.Equals("/resourcehacker/resource_hacker.zip", StringComparison.OrdinalIgnoreCase);
                case "ContextMenuManager":
                    return (url.Host == "github.com" &&
                        url.AbsolutePath.StartsWith("/BluePointLilac/ContextMenuManager/releases/download/", StringComparison.Ordinal)) ||
                        url.Host == "release-assets.githubusercontent.com";
                default:
                    return false;
            }
        }
    }
}
