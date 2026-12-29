using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ToolboxApp.Utils
{
    public static class Snapshot
    {
        internal sealed class DesktopCapture : IDisposable
        {
            private Bitmap _image;
            internal Rectangle Bounds { get; }
            internal WindowSnapTargets Targets { get; }
            internal Rectangle[] Monitors { get; }
            internal PixelSnapDetector PixelTargets { get; private set; }

            internal DesktopCapture(Bitmap image, Rectangle bounds, WindowSnapTargets targets)
                : this(image, bounds, targets, ScreenshotScreenGeometry.GetMonitors()) { }

            internal DesktopCapture(Bitmap image, Rectangle bounds, WindowSnapTargets targets, Rectangle[] monitors)
            {
                _image = image;
                Bounds = bounds;
                Targets = targets;
                var visible = new List<Rectangle>();
                foreach (Rectangle monitor in monitors)
                {
                    Rectangle clipped = Rectangle.Intersect(bounds, monitor);
                    if (clipped.Width > 0 && clipped.Height > 0) visible.Add(clipped);
                }
                Monitors = visible.Count == 0 ? new[] { bounds } : visible.ToArray();
            }

            internal BitmapSource CreatePreview() => CreateBitmapSource(_image);

            internal BitmapSource[] CreatePreviews()
            {
                var previews = new BitmapSource[Monitors.Length];
                for (int i = 0; i < Monitors.Length; i++)
                {
                    Rectangle local = Monitors[i];
                    local.Offset(-Bounds.Left, -Bounds.Top);
                    // 每屏独立纹理，避免整桌面大图超过 GPU 尺寸上限。
                    using (Bitmap image = _image.Clone(local, PixelFormat.Format32bppRgb))
                        previews[i] = CreateBitmapSource(image);
                }
                // 与预览转换顺序使用同一位图，避免并发 LockBits；索引独立于原图生命周期。
                try { PixelTargets = new PixelSnapDetector(_image, new Point(Bounds.Left, Bounds.Top)); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                return previews;
            }

            internal Bitmap Crop(Rectangle selection)
            {
                Rectangle clipped = Rectangle.Intersect(Bounds, selection);
                if (clipped.Width < 2 || clipped.Height < 2)
                    throw new ArgumentException("截图区域超出屏幕范围");
                clipped.Offset(-Bounds.Left, -Bounds.Top);
                return _image.Clone(clipped, PixelFormat.Format32bppRgb);
            }

            public void Dispose() => Interlocked.Exchange(ref _image, null)?.Dispose();
        }

        internal static DesktopCapture CaptureDesktop()
        {
            Rectangle[] monitors = ScreenshotScreenGeometry.GetMonitors();
            Rectangle bounds = ScreenshotScreenGeometry.GetDesktopBounds(monitors);
            Bitmap image = CaptureRectangle(bounds);
            try { return new DesktopCapture(image, bounds, WindowSnapTargets.Capture(bounds), monitors); }
            catch { image.Dispose(); throw; }
        }

        internal static Task WaitForScreenUpdateAsync(CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScreenshotNativeMethods.DwmFlush();
                cancellationToken.ThrowIfCancellationRequested();
            }, cancellationToken);
        }

        public static Task<Bitmap> CaptureRegionAsync(CancellationToken cancellationToken = default) =>
            CaptureRegionAsync(null, cancellationToken);

        internal static async Task<Bitmap> CaptureRegionAsync(DesktopCapture capture, CancellationToken cancellationToken)
        {
            if (capture == null) cancellationToken.ThrowIfCancellationRequested();
            using (capture = capture ?? CaptureDesktop())
            {
                cancellationToken.ThrowIfCancellationRequested();
                BitmapSource[] previews = await Task.Run(capture.CreatePreviews, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Rectangle? selected = await RegionSelectionSession.SelectAsync(previews, capture.Bounds,
                    capture.Monitors, capture.Targets, cancellationToken, capture.PixelTargets);
                cancellationToken.ThrowIfCancellationRequested();
                if (!selected.HasValue) return null;
                return await Task.Run(() => capture.Crop(selected.Value), cancellationToken);
            }
        }

        // 调用方持有冻结图；交互操作（含异步识别）全部结束后才能释放它。
        internal static async Task CaptureWithActionsAsync(DesktopCapture capture, bool region,
            Func<ScreenshotAction, Rectangle, IReadOnlyList<Rectangle>, System.Windows.Window, CancellationToken, Action<string>, Task<bool>> execute,
            CancellationToken cancellationToken)
        {
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            cancellationToken.ThrowIfCancellationRequested();
            BitmapSource[] previews = await Task.Run(capture.CreatePreviews, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await RegionSelectionSession.RunInteractiveAsync(previews, capture.Bounds, capture.Monitors,
                capture.Targets, cancellationToken, capture.PixelTargets, execute, region ? (Rectangle?)null : capture.Bounds);
            cancellationToken.ThrowIfCancellationRequested();
        }

        public static Bitmap CaptureRegion(CancellationToken cancellationToken = default)
        {
            Task<Bitmap> task = CaptureRegionAsync(cancellationToken);
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                _ = task.ContinueWith(completed => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            return task.GetAwaiter().GetResult();
        }

        public static Bitmap CaptureRegionToClipboard()
        {
            Bitmap cropped = CaptureRegion();
            if (cropped == null) return null;
            try { SetClipboardImage(cropped); return cropped; }
            catch { cropped.Dispose(); throw; }
        }

        public static Bitmap CaptureAllScreensToClipboard()
        {
            Bitmap shot = CaptureAllScreens();
            try { SetClipboardImage(shot); return shot; }
            catch { shot.Dispose(); throw; }
        }

        public static Bitmap CaptureRectangle(Rectangle virtualRect)
        {
            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
                return CapturePhysicalRectangle(virtualRect);
        }

        internal static Bitmap CaptureAllScreens() => CaptureRectangle(ScreenshotScreenGeometry.GetDesktopBounds());

        private static Bitmap CapturePhysicalRectangle(Rectangle virtualRect)
        {
            if (virtualRect.Width <= 0 || virtualRect.Height <= 0)
                throw new ArgumentException("Capture rectangle is empty.", nameof(virtualRect));
            // BitBlt 不保证 Alpha 字节有效，桌面画面按不透明 RGB 保存。
            Bitmap result = new Bitmap(virtualRect.Width, virtualRect.Height, PixelFormat.Format32bppRgb);
            // NULL 获取完整屏幕 DC，避免桌面窗口的主屏兼容边界限制副屏读取。
            IntPtr desktopDc = ScreenshotNativeMethods.GetDC(IntPtr.Zero);
            if (desktopDc == IntPtr.Zero)
            { result.Dispose(); throw new InvalidOperationException("GetDC failed."); }
            try
            {
                using (Graphics g = Graphics.FromImage(result))
                {
                    IntPtr targetDc = g.GetHdc();
                    try
                    {
                        if (!ScreenshotNativeMethods.BitBlt(targetDc, 0, 0, virtualRect.Width, virtualRect.Height,
                            desktopDc, virtualRect.X, virtualRect.Y,
                            ScreenshotNativeMethods.SRCCOPY | ScreenshotNativeMethods.CAPTUREBLT))
                            throw new InvalidOperationException("BitBlt failed.");
                    }
                    finally { g.ReleaseHdc(targetDc); }
                }
                return result;
            }
            catch { result.Dispose(); throw; }
            finally { ScreenshotNativeMethods.ReleaseDC(IntPtr.Zero, desktopDc); }
        }

        internal static BitmapSource CreateBitmapSource(Bitmap bitmap)
        {
            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                var source = BitmapSource.Create(bitmap.Width, bitmap.Height, 96, 96,
                    System.Windows.Media.PixelFormats.Bgr32, null,
                    data.Scan0, Math.Abs(data.Stride) * bitmap.Height, data.Stride);
                source.Freeze();
                return source;
            }
            finally { bitmap.UnlockBits(data); }
        }

        public static Task SetClipboardImageAsync(Bitmap bitmap) =>
            SetClipboardImageCancellableAsync(bitmap, CancellationToken.None);

        internal static Task SetClipboardImageCancellableAsync(Bitmap bitmap, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try { Clipboard.SetImage(bitmap); break; }
                        catch (System.Runtime.InteropServices.ExternalException) when (attempt < 5)
                        {
                            if (cancellationToken.WaitHandle.WaitOne(80)) cancellationToken.ThrowIfCancellationRequested();
                        }
                    }
                    completion.TrySetResult(true);
                }
                catch (OperationCanceledException) { completion.TrySetCanceled(); }
                catch (Exception ex) { completion.TrySetException(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }

        public static void SetClipboardImage(Bitmap bitmap)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try { Clipboard.SetImage(bitmap); return; }
                catch { Thread.Sleep(80); }
            }
            Clipboard.SetImage(bitmap);
        }
    }
}
