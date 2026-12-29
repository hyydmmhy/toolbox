using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ToolboxApp.Utils
{
    // 通用截图与快速 OCR 共用忙碌/取消状态，防止两个入口同时争用遮罩和剪贴板。
    internal sealed class ScreenshotOcrController
    {
        private readonly MainWindow _owner;
        private readonly ScreenshotPinService _pins;
        private CancellationTokenSource _cancellation;
        private Task _operation = Task.CompletedTask;
        private bool _exiting;

        internal ScreenshotOcrController(MainWindow owner)
        {
            _owner = owner;
            _pins = new ScreenshotPinService();
            _pins.NotificationRequested += message =>
            {
                Action apply = () =>
                {
                    if (_exiting) return;
                    SetStatus(message);
                    Notify(message);
                };
                if (_owner.Dispatcher.CheckAccess()) apply();
                else if (!_owner.Dispatcher.HasShutdownStarted) _owner.Dispatcher.BeginInvoke(apply);
            };
            Hotkey = new ScreenshotOcrHotkey();
            CaptureHotkey = new ScreenshotOcrHotkey("screenshot-hotkey.txt", "Ctrl+Alt+S", 0x5211);
            Hotkey.Pressed += () => { _ = StartAsync(preserveCurrentScreen: true); };
            CaptureHotkey.Pressed += () => { _ = CaptureAsync(preserveCurrentScreen: true); };
        }

        internal ScreenshotOcrHotkey Hotkey { get; }
        internal ScreenshotOcrHotkey CaptureHotkey { get; }
        internal BitmapSource PreviewImage { get; private set; }
        internal bool IsBusy { get; private set; }
        internal bool HideMainWindow { get; set; } = true;
        internal string Status { get; private set; } = "";
        internal event Action Changed;
        internal event Action<string> NotificationRequested;

        internal Task InitializeAsync() => Task.WhenAll(Hotkey.InitializeAsync(_owner), CaptureHotkey.InitializeAsync(_owner));
        internal Task StartAsync(bool preserveCurrentScreen = false) => Begin(true, true, preserveCurrentScreen);
        internal Task CaptureAsync(bool region = true, bool preserveCurrentScreen = false) => Begin(false, region, preserveCurrentScreen);

        internal Task PinClipboardAsync()
        {
            if (_exiting || IsBusy || _owner.IsScreenshotCaptureBusy) return Task.CompletedTask;
            _operation = PinClipboardCoreAsync();
            return _operation;
        }

        private async Task PinClipboardCoreAsync()
        {
            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            IsBusy = true;
            SetStatus("正在读取剪贴板图片…");
            try
            {
                await Task.Yield();
                bool pinned = await _pins.PinClipboardAsync(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                SetStatus(pinned ? "已贴到屏幕" : "剪贴板中没有图片");
                if (!pinned) Notify(Status);
            }
            catch (OperationCanceledException) { SetStatus("已取消贴图"); }
            catch (Exception ex) { SetStatus("贴图失败：" + ex.Message); Notify(Status); }
            finally
            {
                _cancellation = null;
                cancellation.Dispose();
                IsBusy = false;
                Changed?.Invoke();
            }
        }

        private Task Begin(bool quickOcr, bool region, bool preserveCurrentScreen)
        {
            if (_exiting || IsBusy || _owner.IsScreenshotCaptureBusy) return Task.CompletedTask;
            Snapshot.DesktopCapture frozen = null;
            try
            {
                // 快捷键先冻结，再更新控件/激活遮罩，保留当前工具箱及临时弹窗。
                if (preserveCurrentScreen) frozen = Snapshot.CaptureDesktop();
            }
            catch (Exception ex)
            {
                SetStatus("截图失败：" + ex.Message);
                Notify(Status);
                return Task.CompletedTask;
            }
            _operation = RunAsync(frozen, quickOcr, region);
            return _operation;
        }

        private async Task RunAsync(Snapshot.DesktopCapture frozen, bool quickOcr, bool region)
        {
            var cancellation = new CancellationTokenSource();
            _cancellation = cancellation;
            IsBusy = true;
            SetStatus(region ? "请框选截图区域，ESC 或右键取消" : "正在截取全屏…");
            bool hide = frozen == null && HideMainWindow && _owner.IsVisible && _owner.WindowState != WindowState.Minimized;
            try
            {
                // 先返回 Begin 完成 _operation 赋值，退出可准确等待整个交互会话。
                await Task.Yield();
                if (hide)
                {
                    _owner.EnterCaptureHide();
                    await Snapshot.WaitForScreenUpdateAsync(cancellation.Token);
                }
                cancellation.Token.ThrowIfCancellationRequested();
                frozen = frozen ?? Snapshot.CaptureDesktop();
                if (quickOcr)
                {
                    Bitmap image;
                    try { image = await Snapshot.CaptureRegionAsync(frozen, cancellation.Token); }
                    finally { RestoreOwner(hide); hide = false; }
                    using (image)
                    {
                        if (image == null) { SetStatus("已取消截图识别"); return; }
                        await UpdatePreviewAsync(image, cancellation.Token);
                        if (!await RecognizeAndCopyAsync(image, cancellation.Token, SetStatus)) Notify(Status);
                    }
                    return;
                }

                bool completed = false;
                var capture = frozen;
                await Snapshot.CaptureWithActionsAsync(capture, region, async (action, rectangle, marks, owner, token, report) =>
                {
                    Action<string> status = text =>
                    {
                        if (_exiting || token.IsCancellationRequested) return;
                        SetStatus(text);
                        report(text);
                    };
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        using (Bitmap image = await Task.Run(() =>
                        {
                            Bitmap cropped = capture.Crop(rectangle);
                            try
                            {
                                ScreenshotAnnotations.DrawRectangleMarks(cropped, rectangle, marks);
                                return cropped;
                            }
                            catch
                            {
                                cropped.Dispose();
                                throw;
                            }
                        }, token))
                        {
                            await UpdatePreviewAsync(image, token);
                            bool success;
                            switch (action)
                            {
                                case ScreenshotAction.CopyImage:
                                    status("正在复制图片…");
                                    await Snapshot.SetClipboardImageCancellableAsync(image, token);
                                    token.ThrowIfCancellationRequested();
                                    status("图片已复制到剪贴板");
                                    Notify(Status);
                                    success = true;
                                    break;
                                case ScreenshotAction.RecognizeText:
                                    success = await RecognizeAndCopyAsync(image, token, status);
                                    break;
                                case ScreenshotAction.SaveImage:
                                    success = await SaveAsync(image, owner, token, status);
                                    break;
                                case ScreenshotAction.PinImage:
                                    token.ThrowIfCancellationRequested();
                                    _pins.Pin(PreviewImage, rectangle);
                                    status("已贴到屏幕");
                                    success = true;
                                    break;
                                default:
                                    throw new InvalidOperationException("未知截图操作");
                            }
                            completed |= success;
                            return success;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        if (!_exiting && !cancellation.IsCancellationRequested) SetStatus("已取消当前操作，可继续选择其他操作");
                        throw;
                    }
                    catch (Exception ex)
                    {
                        status("操作失败：" + ex.Message);
                        return false;
                    }
                }, cancellation.Token);
                if (!completed) SetStatus("已取消截图");
            }
            catch (OperationCanceledException) { SetStatus(quickOcr ? "已取消截图识别" : "已取消截图"); }
            catch (Exception ex)
            {
                SetStatus((quickOcr ? "截图识别失败：" : "截图失败：") + ex.Message);
                Notify(Status);
            }
            finally
            {
                RestoreOwner(hide);
                frozen?.Dispose();
                _cancellation = null;
                cancellation.Dispose();
                IsBusy = false;
                Changed?.Invoke();
            }
        }

        private async Task<bool> RecognizeAndCopyAsync(Bitmap image, CancellationToken token, Action<string> report)
        {
            token.ThrowIfCancellationRequested();
            report("正在准备识别…");
            if (!OcrModelManager.IsReady) report("首次使用正在准备 OCR 模型，可取消识别");
            bool reporting = true;
            var progress = new Progress<(string Message, int Percent)>(value =>
            {
                if (!reporting || _exiting || token.IsCancellationRequested) return;
                report(value.Percent >= 0 && value.Percent < 100
                    ? $"{value.Message}（{value.Percent}%）" : value.Message);
            });
            string text;
            try
            {
                text = await OcrService.RecognizeAsync(image,
                    (message, percent) => ((IProgress<(string, int)>)progress).Report((message, percent)), token);
            }
            finally { reporting = false; }
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text))
            {
                report("未识别到文字");
                return false;
            }
            report("正在复制文字…");
            // 重试与退避已集中在 ClipboardHelper，这里不再叠加外层短循环。
            if (await ClipboardHelper.SetTextIfActiveAsync(text, token))
            {
                report("已识别并复制到剪贴板");
                Notify(Status);
                return true;
            }
            string reason = ClipboardHelper.LastError;
            report(string.IsNullOrEmpty(reason)
                ? "识别完成，复制失败，剪贴板被其他程序占用"
                : "识别完成，复制失败，剪贴板被其他程序占用（" + reason + "）");
            return false;
        }

        private async Task<bool> SaveAsync(Bitmap image, Window owner, CancellationToken token, Action<string> report)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存截图",
                FileName = "screenshot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                Filter = "PNG 图片|*.png|JPEG 图片|*.jpg|BMP 图片|*.bmp",
                DefaultExt = ".png",
                AddExtension = true,
                OverwritePrompt = true
            };
            token.ThrowIfCancellationRequested();
            bool? accepted;
            using (var cancellation = new ScreenshotSaveDialogCancellation(owner, token))
            {
                token.ThrowIfCancellationRequested();
                accepted = dialog.ShowDialog(owner);
            }
            token.ThrowIfCancellationRequested();
            if (accepted != true) { report("已取消保存"); return false; }
            report("正在保存图片…");
            await SaveImageAsync(image, dialog.FileName, token);
            report("截图已保存");
            return true;
        }

        // 同目录临时文件编码完成后再提交，失败或取消不破坏已有文件。
        internal static Task SaveImageAsync(Bitmap image, string path, CancellationToken token)
        {
            return Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                string target = Path.GetFullPath(path);
                string temporary = Path.Combine(Path.GetDirectoryName(target), ".toolbox-screenshot-" + Guid.NewGuid().ToString("N") + ".tmp");
                ImageFormat format;
                switch (Path.GetExtension(target).ToLowerInvariant())
                {
                    case ".jpg": case ".jpeg": format = ImageFormat.Jpeg; break;
                    case ".bmp": format = ImageFormat.Bmp; break;
                    default: format = ImageFormat.Png; break;
                }
                try
                {
                    image.Save(temporary, format);
                    token.ThrowIfCancellationRequested();
                    if (File.Exists(target)) File.Replace(temporary, target, null);
                    else File.Move(temporary, target);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }, token);
        }

        private async Task UpdatePreviewAsync(Bitmap image, CancellationToken token)
        {
            var preview = await Task.Run(() => Snapshot.CreateBitmapSource(image), token);
            token.ThrowIfCancellationRequested();
            if (_exiting) return;
            PreviewImage = preview;
            Changed?.Invoke();
        }

        private void RestoreOwner(bool hidden)
        {
            if (!hidden || _exiting) return;
            _owner.ExitCaptureHide();
        }

        internal void Cancel()
        {
            if (_cancellation == null) return;
            _cancellation.Cancel();
            SetStatus("正在取消截图…");
        }

        internal async Task ShutdownAsync()
        {
            _exiting = true;
            Hotkey.Dispose();
            CaptureHotkey.Dispose();
            Cancel();
            await _operation;
            await _pins.ShutdownAsync();
        }

        private void SetStatus(string text) { Status = text; Changed?.Invoke(); }
        private void Notify(string text) { if (!_exiting) NotificationRequested?.Invoke(text); }
    }
}
