using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Newtonsoft.Json.Linq;
using ToolboxApp.Utils;

namespace ToolboxApp.Views.Other
{
    public partial class CurlPage : UserControl
    {
        // 二进制响应字节缓存：保存为文件按钮用
        private byte[] _lastBinaryBody;
        private string _lastBinaryCtype;

        public CurlPage()
        {
            InitializeComponent();
            // 粘贴后保持滚动条在左上，避免长 cURL 命令粘进来后跳到最右最下
            DataObject.AddPastingHandler(TxtCommand, OnCommandPaste);
        }

        private void OnCommandPaste(object sender, DataObjectPastingEventArgs e)
        {
            // 取消 WPF 默认粘贴，自己同步插入 + 立刻 ScrollToHome，
            // 全程在一个 dispatcher tick 内完成，渲染时只看到最终状态，无闪烁。
            string text = null;
            if (e.DataObject.GetDataPresent(DataFormats.UnicodeText))
                text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
            else if (e.DataObject.GetDataPresent(DataFormats.Text))
                text = e.DataObject.GetData(DataFormats.Text) as string;
            if (text == null) return;

            e.CancelCommand();
            TxtCommand.SelectedText = text;
            // 关键：把光标移回 0，否则 WPF 在本次 tick 结束后会自动把光标（在文本末尾）滚入视图，覆盖 ScrollToHome
            TxtCommand.CaretIndex = 0;
            TxtCommand.ScrollToHome();
        }

        private async void BtnExecute_Click(object sender, RoutedEventArgs e)
        {
            var command = TxtCommand.Text.Trim();
            if (string.IsNullOrEmpty(command))
            {
                ThemedMessageBox.Show("请输入 cURL 命令", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LblStatus.Text = "解析中...";
            TxtResponse.Text = "";
            _lastBinaryBody = null;
            BtnSaveBody.IsEnabled = false;

            CurlParser.Parsed parsed;
            try
            {
                parsed = CurlParser.Parse(command);
            }
            catch (Exception ex)
            {
                LblStatus.Text = "失败";
                TxtResponse.Text = "解析失败: " + ex.Message;
                return;
            }

            if (ChkInsecureOverride.IsChecked == true) parsed.Insecure = true;

            BtnExecute.IsEnabled = false;
            LblStatus.Text = "执行中...";

            CurlExecutor.Result result;
            try
            {
                result = await CurlExecutor.ExecuteAsync(parsed, CancellationToken.None);
            }
            finally
            {
                BtnExecute.IsEnabled = true;
            }

            if (!string.IsNullOrEmpty(result.Error))
            {
                LblStatus.Text = "失败";
                TxtResponse.Text = result.Error;
                return;
            }

            // 组装输出：解码、格式化放到后台线程；超大响应只展示前段，
            // 否则巨量文本塞进 TextBox 后每次切页重排都会卡住 UI。
            bool formatOn = ChkFormat.IsChecked == true;
            bool isText = CurlExecutor.IsTextContentType(result.ContentType);

            LblStatus.Text = "正在整理响应...";
            string displayText;
            bool truncated;
            try
            {
                var built = await Task.Run(() => BuildDisplayText(parsed, result, formatOn, isText));
                displayText = built.Text;
                truncated = built.Truncated;
            }
            catch (Exception ex)
            {
                LblStatus.Text = "失败";
                TxtResponse.Text = "整理响应失败: " + ex.Message;
                return;
            }

            TxtResponse.Text = displayText;
            if (result.ResponseBody != null && result.ResponseBody.Length > 0)
            {
                _lastBinaryBody = result.ResponseBody;
                _lastBinaryCtype = result.ContentType;
                BtnSaveBody.IsEnabled = true;
            }
            else
            {
                _lastBinaryBody = null;
                _lastBinaryCtype = null;
                BtnSaveBody.IsEnabled = false;
            }
            LblStatus.Text = truncated
                ? $"完成 ({result.ElapsedMs}ms)，内容过大已截断显示"
                : $"完成 ({result.ElapsedMs}ms)";
        }

        // 显示到 TextBox 的最大字符数，避免超大文本导致切页重排卡顿。
        private const int MaxDisplayChars = 100_000;
        // 超过该长度不再尝试 JSON 格式化，避免长时间解析。
        private const int MaxFormatChars = 2_000_000;

        private static (string Text, bool Truncated) BuildDisplayText(
            CurlParser.Parsed parsed, CurlExecutor.Result result, bool formatOn, bool isText)
        {
            var sb = new StringBuilder();
            sb.Append("> ").Append(parsed.Method).Append(' ').AppendLine(parsed.Url);

            if (parsed.Body != null)
            {
                string reqBody = TryFormatJson(parsed.Body, formatOn);
                if (formatOn)
                {
                    sb.AppendLine();
                    sb.AppendLine("请求正文（格式化）：");
                    sb.AppendLine(reqBody);
                }
            }

            sb.AppendLine();
            sb.Append("HTTP ").Append(result.StatusCode).Append(' ').Append(result.StatusText)
              .Append("  (").Append(result.ElapsedMs).AppendLine("ms)");
            foreach (var h in result.ResponseHeaders)
                sb.Append(h.Key).Append(": ").AppendLine(h.Value);
            sb.AppendLine();

            string body;
            if (isText)
            {
                body = (result.ResponseBody?.Length > 0)
                    ? DecodeAsText(result.ResponseBody, result.ContentType)
                    : "";
                bool canFormat = body.Length <= MaxFormatChars;
                if (formatOn && canFormat)
                {
                    sb.AppendLine("响应（格式化）：");
                }
                else if (formatOn)
                {
                    sb.AppendLine("响应（内容过大，已跳过格式化）：");
                }
                body = TryFormatJson(body, formatOn && canFormat);
            }
            else
            {
                int size = result.ResponseBody?.Length ?? 0;
                body = $"[二进制响应内容已省略：Content-Type={result.ContentType ?? "unknown"}，大小={size} 字节]";
            }
            sb.Append(body);

            string text = sb.ToString();
            if (text.Length <= MaxDisplayChars) return (text, false);
            int total = text.Length;
            return (text.Substring(0, MaxDisplayChars)
                + $"\r\n\r\n……（内容过大，仅显示前 {MaxDisplayChars:N0} 字符，全文共 {total:N0} 字符；完整内容可点击「保存响应为文件」保存）", true);
        }

        private static string TryFormatJson(string s, bool enable)
        {
            if (!enable || string.IsNullOrEmpty(s)) return s;
            var t = s.TrimStart();
            if (!(t.StartsWith("{") || t.StartsWith("["))) return s;
            try
            {
                return JToken.Parse(s).ToString(Newtonsoft.Json.Formatting.Indented);
            }
            catch
            {
                return s;
            }
        }

        private static string DecodeAsText(byte[] bytes, string contentType)
        {
            // 优先按 Content-Type charset 解码，缺省 UTF-8
            try
            {
                if (!string.IsNullOrEmpty(contentType))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(
                        contentType, @"charset\s*=\s*([^;\s""']+)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        var enc = Encoding.GetEncoding(m.Groups[1].Value);
                        return enc.GetString(bytes);
                    }
                }
            }
            catch { }
            return Encoding.UTF8.GetString(bytes);
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            TxtCommand.Text = "";
            TxtResponse.Text = "";
            LblStatus.Text = "";
            _lastBinaryBody = null;
            BtnSaveBody.IsEnabled = false;
        }

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(TxtResponse.Text))
            {
                ThemedMessageBox.Show("没有可复制内容", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!await ClipboardHelper.SetTextAsync(TxtResponse.Text))
            {
                LblStatus.Text = "复制失败：剪贴板被其他程序占用，请稍后重试";
                return;
            }
            LblStatus.Text = "已复制到剪贴板";
        }

        private void BtnSaveBody_Click(object sender, RoutedEventArgs e)
        {
            if (_lastBinaryBody == null || _lastBinaryBody.Length == 0)
            {
                ThemedMessageBox.Show("没有可保存的响应体", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存响应体",
                FileName = "response" + GuessExtension(_lastBinaryCtype),
                Filter = "所有文件|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            try
            {
                File.WriteAllBytes(dlg.FileName, _lastBinaryBody);
                LblStatus.Text = "已保存: " + dlg.FileName;
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show("保存失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string GuessExtension(string ctype)
        {
            if (string.IsNullOrEmpty(ctype)) return ".bin";
            var c = ctype.ToLowerInvariant();
            if (c.StartsWith("image/png")) return ".png";
            if (c.StartsWith("image/jpeg") || c.StartsWith("image/jpg")) return ".jpg";
            if (c.StartsWith("image/gif")) return ".gif";
            if (c.StartsWith("image/webp")) return ".webp";
            if (c.StartsWith("image/bmp")) return ".bmp";
            if (c.StartsWith("image/")) return ".img";
            if (c.StartsWith("application/pdf")) return ".pdf";
            if (c.StartsWith("application/zip")) return ".zip";
            if (c.StartsWith("application/octet-stream")) return ".bin";
            if (c.StartsWith("audio/mpeg")) return ".mp3";
            if (c.StartsWith("video/mp4")) return ".mp4";
            if (c.Contains("json")) return ".json";
            if (c.Contains("xml")) return ".xml";
            if (c.StartsWith("text/") || c.StartsWith("application/javascript") ||
                c.StartsWith("application/x-www-form-urlencoded")) return ".txt";
            return ".bin";
        }
    }
}
