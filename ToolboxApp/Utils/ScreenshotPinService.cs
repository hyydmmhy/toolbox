using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ToolboxApp.Utils
{
    // 贴图不拥有主窗口；主窗口隐藏、切换页面均不会带走已固定的图片。
    internal sealed class ScreenshotPinService
    {
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly List<ScreenshotPinWindow> _windows = new List<ScreenshotPinWindow>();
        private readonly HashSet<Task> _clipboardReads = new HashSet<Task>();
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private Task _shutdownTask;
        private bool _exiting;

        public event Action<string> NotificationRequested;

        public void Pin(BitmapSource frozen, Rectangle? physicalBounds = null)
        {
            _dispatcher.VerifyAccess();
            if (_exiting) return;
            if (frozen == null) throw new ArgumentNullException(nameof(frozen));
            if (!frozen.IsFrozen)
            {
                frozen = frozen.Clone();
                frozen.Freeze();
            }
            var window = new ScreenshotPinWindow(frozen, physicalBounds);
            window.NotificationRequested += Notify;
            window.Closed += (sender, args) =>
            {
                window.NotificationRequested -= Notify;
                _windows.Remove(window);
            };
            _windows.Add(window);
            try { window.Show(); }
            catch
            {
                _windows.Remove(window);
                window.NotificationRequested -= Notify;
                _ = window.CloseAsync();
                throw;
            }
        }

        public async Task<bool> PinClipboardAsync(CancellationToken token = default)
        {
            _dispatcher.VerifyAccess();
            token.ThrowIfCancellationRequested();
            if (_exiting) throw new OperationCanceledException("贴图服务正在退出");
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token))
            {
                Task<BitmapSource> read = ReadClipboardImageAsync(linked.Token);
                _clipboardReads.Add(read);
                try
                {
                    BitmapSource image = await read;
                    linked.Token.ThrowIfCancellationRequested();
                    if (_exiting) throw new OperationCanceledException(linked.Token);
                    if (image == null)
                    {
                        return false;
                    }
                    Pin(image);
                    return true;
                }
                finally { _clipboardReads.Remove(read); }
            }
        }

        public Task ShutdownAsync()
        {
            _dispatcher.VerifyAccess();
            if (_shutdownTask != null) return _shutdownTask;
            _exiting = true;
            _shutdown.Cancel();
            _shutdownTask = ShutdownCoreAsync();
            return _shutdownTask;
        }

        private async Task ShutdownCoreAsync()
        {
            Task[] pending = _windows.Select(window => window.CloseAsync())
                .Concat(_clipboardReads).ToArray();
            try { await Task.WhenAll(pending); }
            catch (OperationCanceledException) { }
            catch (Exception) { /* 读剪贴板失败由入口调用者显示；退出仍等待全部任务。 */ }
            finally { _shutdown.Dispose(); }
        }

        private void Notify(string text)
        {
            if (!_exiting) NotificationRequested?.Invoke(text);
        }

        private static Task<BitmapSource> ReadClipboardImageAsync(CancellationToken token)
        {
            var completion = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    BitmapSource source = System.Windows.Clipboard.GetImage();
                    if (source == null) { completion.TrySetResult(null); return; }
                    // 剪贴板可能返回延迟读取的数据对象。复制像素后再跨 STA 传递，
                    // 之后剪贴板被替换也不会影响这张贴图。
                    var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                    int stride = checked(converted.PixelWidth * 4);
                    byte[] pixels = new byte[checked(stride * converted.PixelHeight)];
                    converted.CopyPixels(pixels, stride, 0);
                    token.ThrowIfCancellationRequested();
                    BitmapSource independent = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight,
                        96, 96, PixelFormats.Bgra32, null, pixels, stride);
                    independent.Freeze();
                    completion.TrySetResult(independent);
                }
                catch (OperationCanceledException) { completion.TrySetCanceled(); }
                catch (Exception ex) { completion.TrySetException(ex); }
            }) { IsBackground = true, Name = "Toolbox clipboard image reader" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }
    }
}
