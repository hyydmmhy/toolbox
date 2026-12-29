using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

using Microsoft.Win32;
using ToolboxApp.Utils;

namespace ToolboxApp.Views.Other
{
    public partial class OcrPage : UserControl
    {
        private CancellationTokenSource _cts;
        private bool _clearingCache;
        private int _lastStatusTick;

        public OcrPage()
        {
            InitializeComponent();
        }

        // ───────────────── 输入 ─────────────────

        private async void BtnFromClipboard_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null || _clearingCache) return;
            if (!System.Windows.Clipboard.ContainsImage())
            {
                ThemedMessageBox.Show("剪贴板中没有图片", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var image = System.Windows.Clipboard.GetImage();
            if (image == null) return;

            try
            {
                TxtResult.Text = await RecognizeAsync(image);
            }
            catch (Exception ex)
            {
                LblStatus.Text = "识别失败: " + ex.Message;
            }
        }

        private async void BtnFromFile_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null || _clearingCache) return;
            var dlg = new OpenFileDialog
            {
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp",
                Title = "选择图片"
            };
            if (dlg.ShowDialog() != true) return;

            try
            {
                TxtResult.Text = await RecognizeAsync(dlg.FileName);
            }
            catch (Exception ex)
            {
                LblStatus.Text = "识别失败: " + ex.Message;
            }
        }

        // ───────────────── 识别 ─────────────────

        /// <summary>识别剪贴板里的 BitmapSource。</summary>
        private async Task<string> RecognizeAsync(BitmapSource source)
        {
            if (_cts != null || _clearingCache) return TxtResult.Text;
            var cancellation = new CancellationTokenSource();
            _cts = cancellation;
            SetBusy(true);
            LblStatus.Text = "准备中…";
            TxtResult.Text = string.Empty;

            try
            {
                // 冻结后的 WPF 位图可安全传给后台线程，避免编码图片时阻塞界面。
                var frozen = (BitmapSource)source.GetAsFrozen();
                using (var bmp = await Task.Run(() => BitmapSourceToGdi(frozen), cancellation.Token))
                    return await RunOnBackground(bmp, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                LblStatus.Text = "已取消";
                return string.Empty;
            }
            finally
            {
                if (ReferenceEquals(_cts, cancellation))
                {
                    _cts = null;
                    SetBusy(false);
                }
                cancellation.Dispose();
            }
        }

        /// <summary>识别文件（.jpg / .png / .bmp / .tiff）。</summary>
        private async Task<string> RecognizeAsync(string path)
        {
            if (_cts != null || _clearingCache) return TxtResult.Text;
            var cancellation = new CancellationTokenSource();
            _cts = cancellation;
            SetBusy(true);
            LblStatus.Text = "准备中…";
            TxtResult.Text = string.Empty;

            try
            {
                using (var bmp = await Task.Run(() =>
                {
                    var image = new Bitmap(path);
                    ApplyExifOrientation(image);
                    return image;
                }, cancellation.Token))
                    return await RunOnBackground(bmp, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                LblStatus.Text = "已取消";
                return string.Empty;
            }
            finally
            {
                if (ReferenceEquals(_cts, cancellation))
                {
                    _cts = null;
                    SetBusy(false);
                }
                cancellation.Dispose();
            }
        }

        /// <summary>按 EXIF 方向旋转位图（手机竖拍照片，tag 0x0112）。</summary>
        private static void ApplyExifOrientation(Bitmap bmp)
        {
            try
            {
                var tagId = 0x0112;
                var props = bmp.PropertyIdList;
                bool has = false;
                foreach (var p in props) if (p == tagId) { has = true; break; }
                if (!has) return;

                var item = bmp.GetPropertyItem(tagId);
                int orientation = (item?.Value != null && item.Value.Length > 0) ? item.Value[0] : 1;
                switch (orientation)
                {
                    case 2: bmp.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                    case 3: bmp.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                    case 4: bmp.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                    case 5: bmp.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                    case 6: bmp.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                    case 7: bmp.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                    case 8: bmp.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
                }
            }
            catch { /* EXIF 缺失或损坏时忽略 */ }
        }

        private async Task<string> RunOnBackground(Bitmap bitmap, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            var result = await OcrService.RecognizeAsync(bitmap, OnModelProgress, token);
            token.ThrowIfCancellationRequested();
            sw.Stop();
            if (string.IsNullOrWhiteSpace(result))
            {
                LblStatus.Text = "未识别到文字";
                return string.Empty;
            }

            int lineCount = result.Split(new[] { Environment.NewLine }, StringSplitOptions.None).Length;
            LblStatus.Text = $"识别完成（{lineCount} 行，{sw.Elapsed.TotalMilliseconds:0} ms）";
            return result + Environment.NewLine;
        }

        /// <summary>把模型进度刷到界面，节流 120 ms 一次，避免回调过密。</summary>
        private void OnModelProgress(string message, int percent)
        {
            var cancellation = _cts;
            if (cancellation == null || cancellation.IsCancellationRequested) return;
            var text = percent >= 0 && percent < 100 ? $"{message}（{percent}%）" : message;
            int now = Environment.TickCount;
            int last = Volatile.Read(ref _lastStatusTick);
            if (percent >= 0 && percent < 100 && unchecked((uint)(now - last)) < 120) return;
            Interlocked.Exchange(ref _lastStatusTick, now);

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(_cts, cancellation) && !cancellation.IsCancellationRequested)
                    LblStatus.Text = text;
            }));
        }

        /// <summary>把 WPF 的 BitmapSource 转成 GDI+ Bitmap（24bpp，白底）。支持 alpha 铺白底，避免透明区域导致识别失败。</summary>
        private static Bitmap BitmapSourceToGdi(BitmapSource src)
        {
            using (var ms = new MemoryStream())
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
                encoder.Frames.Add(BitmapFrame.Create(src));
                encoder.Save(ms);

                using (var bmp = new Bitmap(ms))
                {
                    var flat = new Bitmap(bmp.Width, bmp.Height,
                        System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(flat))
                    {
                        g.Clear(System.Drawing.Color.White);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);
                    }
                    return flat;
                }
            }
        }

        // ───────────────── 状态 / 复制 / 清除 ─────────────────

        private void SetBusy(bool busy)
        {
            BtnFromClipboard.IsEnabled = !busy;
            BtnFromFile.IsEnabled = !busy;
            BtnClearModel.IsEnabled = !busy;
            BtnCancel.Visibility = busy && !_clearingCache ? Visibility.Visible : Visibility.Collapsed;
            BtnCancel.IsEnabled = busy && !_clearingCache;
        }

        /// <summary>取消排队、下载或识别任务，正在执行的单次推理完成后停止。</summary>
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            CancelRecognition();
            LblStatus.Text = "正在取消…";
        }

        internal void CancelRecognition()
        {
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private async void BtnCopyResult_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtResult.Text))
            {
                if (await ClipboardHelper.SetTextAsync(TxtResult.Text))
                    LblStatus.Text = "已复制到剪贴板";
                else
                    LblStatus.Text = "复制失败：剪贴板被其他程序占用";
            }
            else
            {
                LblStatus.Text = "没有可复制内容";
            }
        }

        private async void BtnClearModel_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null || _clearingCache)
            {
                LblStatus.Text = "正在处理 OCR 任务，请稍后再清除缓存";
                return;
            }

            var result = ThemedMessageBox.Show("确认删除本地 OCR 模型缓存？", "提示",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            _clearingCache = true;
            SetBusy(true);
            LblStatus.Text = "正在等待 OCR 任务结束并清除缓存…";
            try
            {
                await OcrService.ClearCacheAsync();
                LblStatus.Text = "已清除模型缓存，下次识别时会重新下载";
            }
            catch (OperationCanceledException) { LblStatus.Text = "已取消"; }
            catch (Exception ex) { LblStatus.Text = "清除模型缓存失败: " + ex.Message; }
            finally
            {
                _clearingCache = false;
                SetBusy(false);
            }
        }

        /// <summary>在文件资源管理器中打开模型缓存目录。</summary>
        private void BtnOpenModelDir_Click(object sender, RoutedEventArgs e)
        {
            var dir = OcrModelManager.ModelDirectory;
            try
            {
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
                var cached = OcrModelManager.IsReady
                    ? $"（模型已就绪，占用 {OcrModelManager.CacheSizeMb:0.0} MB）"
                    : "（模型尚未下载，首次识别时会自动下载约 14 MB）";
                LblStatus.Text = "已打开模型目录 " + dir + " " + cached;
            }
            catch (Exception ex)
            {
                LblStatus.Text = "打开目录失败: " + ex.Message;
            }
        }
    }
}