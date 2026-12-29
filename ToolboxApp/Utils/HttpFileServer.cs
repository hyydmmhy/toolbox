using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;

namespace ToolboxApp.Utils
{
    internal sealed class HttpFileServer
    {
        private readonly HttpListener _listener;
        private readonly DirectoryInfo _root;
        private readonly HttpTlsBinding _tlsBinding;
        private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();
        private static readonly Regex DeviceName = new Regex(
            @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(COM|LPT)[0-9¹²³]) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public int Port { get; }

        private HttpFileServer(HttpListener listener, DirectoryInfo root, int port, HttpTlsBinding tlsBinding = null)
        {
            _listener = listener;
            _root = root;
            _tlsBinding = tlsBinding;
            Port = port;
        }

        public static HttpFileServer Start(string directory, int preferredPort, X509Certificate2 certificate = null)
        {
            var root = new DirectoryInfo(directory);
            if (preferredPort < 1 || preferredPort > 65535)
                throw new ArgumentOutOfRangeException(nameof(preferredPort));

            bool https = certificate != null;
            string scheme = https ? "https" : "http";
            int firstFallback = https ? 8443 : 8080;
            int lastFallback = firstFallback + 10;
            // HTTP.sys 可以让多个站点共用端口，先跳过已有监听的端口。
            var occupied = new HashSet<int>(IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners().Select(endpoint => endpoint.Port));
            foreach (int port in new[] { preferredPort }.Concat(Enumerable.Range(firstFallback, 11)).Distinct())
            {
                if (occupied.Contains(port)) continue;
                var listener = new HttpListener();
                HttpTlsBinding tlsBinding = null;
                try
                {
                    if (https) tlsBinding = new HttpTlsBinding(port, certificate);
                    listener.Prefixes.Add($"{scheme}://*:{port}/");
                    listener.Start();
                    return new HttpFileServer(listener, root, port, tlsBinding);
                }
                catch (Exception ex)
                {
                    try { listener.Close(); }
                    finally { tlsBinding?.Dispose(); }
                    if (!(ex is Win32Exception error) ||
                        (error.NativeErrorCode != 32 && error.NativeErrorCode != 183 && error.NativeErrorCode != 10048))
                        throw;
                }
            }
            throw new IOException($"指定端口和备用端口 {firstFallback}–{lastFallback} 均不可用");
        }

        public void Stop()
        {
            try { _listener.Abort(); }
            finally { _tlsBinding?.Dispose(); }
        }

        public Task RunAsync()
        {
            // 限制同时传输的数量，一次较慢的下载不会阻塞目录浏览。
            return Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ServeRequestsAsync()));
        }

        private async Task ServeRequestsAsync()
        {
            try
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
                    try
                    {
                        await RespondAsync(context).ConfigureAwait(false);
                        context.Response.Close();
                    }
                    catch (Exception ex) when (ex is IOException || ex is HttpListenerException ||
                                               ex is ObjectDisposedException)
                    {
                        context.Response.Abort();
                    }
                }
            }
            catch (Exception ex) when (!_listener.IsListening &&
                                       (ex is ObjectDisposedException || ex is HttpListenerException)) { }
            catch
            {
                _listener.Abort();
                throw;
            }
        }

        private async Task RespondAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;
            bool head = request.HttpMethod == "HEAD";
            if (!head && request.HttpMethod != "GET")
            {
                response.Headers["Allow"] = "GET, HEAD";
                response.StatusCode = 405;
                response.ContentLength64 = 0;
                return;
            }

            Stream content;
            string contentType;
            try
            {
                // 逐段解析原始路径，查询参数不属于文件名。禁止设备名和可指向目录外的重解析点。
                string rawPath = request.RawUrl.Split('?')[0];
                if (!rawPath.StartsWith("/", StringComparison.Ordinal))
                    throw new ArgumentException();
                var names = rawPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Select(Uri.UnescapeDataString).ToArray();
                string path = _root.FullName;
                var attributes = File.GetAttributes(path);
                foreach (string name in names)
                {
                    if (name.IndexOfAny(InvalidNameChars) >= 0 || name.EndsWith(".", StringComparison.Ordinal) ||
                        name.EndsWith(" ", StringComparison.Ordinal) || DeviceName.IsMatch(name))
                        throw new UnauthorizedAccessException();
                    path = Path.Combine(path, name);
                    attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new UnauthorizedAccessException();
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    string html = DirectoryListing(new DirectoryInfo(path), names);
                    content = new MemoryStream(Encoding.UTF8.GetBytes(html));
                    contentType = "text/html; charset=utf-8";
                }
                else
                {
                    contentType = MimeMapping.GetMimeMapping(path);
                    content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                             65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is ArgumentException || ex is UriFormatException)
            {
                if (ex is FileNotFoundException || ex is DirectoryNotFoundException) response.StatusCode = 404;
                else if (ex is UnauthorizedAccessException) response.StatusCode = 403;
                else if (ex is IOException && !(ex is PathTooLongException)) response.StatusCode = 500;
                else response.StatusCode = 400;
                response.ContentLength64 = 0;
                return;
            }

            using (content)
            {
                response.ContentType = contentType;
                response.ContentLength64 = content.Length;
                if (!head) await content.CopyToAsync(response.OutputStream).ConfigureAwait(false);
            }
        }

        private static string DirectoryListing(DirectoryInfo directory, string[] names)
        {
            string title = "目录 /" + WebUtility.HtmlEncode(string.Join("/", names));
            string url = "/" + string.Concat(names.Select(name => Uri.EscapeDataString(name) + "/"));
            var html = new StringBuilder("<!doctype html><html lang=\"zh-CN\"><meta charset=\"utf-8\"><title>")
                .Append(title).Append("</title><h1>").Append(title).Append("</h1><ul>");
            if (names.Length > 0)
            {
                string parent = url.Substring(0, url.LastIndexOf('/', url.Length - 2) + 1);
                html.Append("<li><a href=\"").Append(parent).Append("\">../</a></li>");
            }
            foreach (var entry in directory.EnumerateFileSystemInfos()
                         .Where(item => (item.Attributes & FileAttributes.ReparsePoint) == 0)
                         .OrderByDescending(item => item is DirectoryInfo)
                         .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                string suffix = entry is DirectoryInfo ? "/" : "";
                html.Append("<li><a href=\"").Append(url).Append(Uri.EscapeDataString(entry.Name))
                    .Append(suffix).Append("\">").Append(WebUtility.HtmlEncode(entry.Name))
                    .Append(suffix).Append("</a></li>");
            }
            return html.Append("</ul></html>").ToString();
        }
    }
}
