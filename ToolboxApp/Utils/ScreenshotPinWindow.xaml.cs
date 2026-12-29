using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

namespace ToolboxApp.Utils
{
    internal sealed partial class ScreenshotPinWindow : Window
    {
        private readonly BitmapSource _image;
        private readonly Rectangle? _physicalBounds;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private Task _operation = Task.CompletedTask;
        private Task _closeOperation;
        private bool _closing;
        private bool _allowClose;
        private bool _isActionBusy;
        private double _zoom = 1;

        internal event Action<string> NotificationRequested;
        internal bool IsActionBusy => _isActionBusy;
        internal double Zoom => _zoom;

        internal ScreenshotPinWindow(BitmapSource image, Rectangle? physicalBounds = null)
        {
            _image = image ?? throw new ArgumentNullException(nameof(image));
            if (!image.IsFrozen) throw new ArgumentException("贴图图片必须已冻结", nameof(image));
            if (image.PixelWidth <= 0 || image.PixelHeight <= 0) throw new ArgumentException("图片尺寸无效", nameof(image));
            _physicalBounds = physicalBounds;
            InitializeComponent();
            PinnedImage.Source = image;
            // 创建 HWND 时先给出有限尺寸，SourceInitialized 再按物理屏幕定位。
            Width = Math.Min(512, Math.Max(3, image.PixelWidth + 2d));
            Height = Math.Min(512, Math.Max(3, image.PixelHeight + 2d));
        }

        private void Window_SourceInitialized(object sender, EventArgs e) => PositionInitially();

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            PositionInitially();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closing && IsVisible) Activate();
            }), DispatcherPriority.ContextIdle);
        }

        private void PositionInitially()
        {
            Point cursor = ScreenshotScreenGeometry.GetCursorPosition();
            Rectangle monitor = FindMonitor(_physicalBounds?.Location ?? cursor);
            Size size = ImageSize(1, monitor);
            int left = _physicalBounds?.Left ?? (monitor.Left + (monitor.Width - size.Width) / 2);
            int top = _physicalBounds?.Top ?? (monitor.Top + (monitor.Height - size.Height) / 2);
            ApplyBounds(ConstrainBounds(new Rectangle(left, top, size.Width, size.Height), monitor));
        }

        private Size ImageSize(double requestedZoom, Rectangle monitor)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            int borderX = Math.Max(2, (int)Math.Ceiling(2 * dpi.DpiScaleX));
            int borderY = Math.Max(2, (int)Math.Ceiling(2 * dpi.DpiScaleY));
            double fit = Math.Min((double)Math.Max(1, monitor.Width - borderX) / _image.PixelWidth,
                (double)Math.Max(1, monitor.Height - borderY) / _image.PixelHeight);
            double maximum = Math.Min(5, fit);
            // 特大图片优先完整留在屏幕内，此时允许低于通常的 10% 下限。
            double minimum = Math.Min(.1, maximum);
            _zoom = Math.Max(minimum, Math.Min(maximum, requestedZoom));
            return new Size(Math.Min(monitor.Width, Math.Max(1, (int)Math.Round(_image.PixelWidth * _zoom) + borderX)),
                Math.Min(monitor.Height, Math.Max(1, (int)Math.Round(_image.PixelHeight * _zoom) + borderY)));
        }

        private void ChangeZoom(double requested, bool anchorCursor)
        {
            Rectangle old = ReadBounds();
            Point cursor = ScreenshotScreenGeometry.GetCursorPosition();
            Rectangle monitor = FindMonitor(anchorCursor ? cursor : new Point(old.Left + old.Width / 2, old.Top + old.Height / 2));
            Size size = ImageSize(requested, monitor);
            double x = anchorCursor ? (double)(cursor.X - old.Left) / Math.Max(1, old.Width) : .5;
            double y = anchorCursor ? (double)(cursor.Y - old.Top) / Math.Max(1, old.Height) : .5;
            int left = anchorCursor ? cursor.X - (int)Math.Round(size.Width * x) : old.Left + (old.Width - size.Width) / 2;
            int top = anchorCursor ? cursor.Y - (int)Math.Round(size.Height * y) : old.Top + (old.Height - size.Height) / 2;
            ApplyBounds(ConstrainBounds(new Rectangle(left, top, size.Width, size.Height), monitor));
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_closing) return;
            ChangeZoom(_zoom * Math.Pow(1.1, e.Delta / 120d), true);
            e.Handled = true;
        }

        private async void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_closing) return;
            if (e.ClickCount == 2) { e.Handled = true; await CloseAsync(); return; }
            try
            {
                DragMove();
                if (!_closing)
                {
                    Rectangle bounds = ReadBounds();
                    Rectangle monitor = FindMonitor(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
                    Size size = ImageSize(_zoom, monitor);
                    ApplyBounds(ConstrainBounds(new Rectangle(bounds.Location, size), monitor));
                }
            }
            catch (InvalidOperationException) { /* 鼠标捕获已结束。 */ }
        }

        private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; await CloseAsync(); }
            else if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key == Key.C || e.Key == Key.S))
            {
                e.Handled = true;
                if (e.Key == Key.C) CopyMenu_Click(this, new RoutedEventArgs());
                else SaveMenu_Click(this, new RoutedEventArgs());
            }
        }

        private void ImageMenu_Opened(object sender, RoutedEventArgs e)
        {
            CopyMenu.IsEnabled = SaveMenu.IsEnabled = !_isActionBusy && !_closing;
            TopmostMenu.IsChecked = Topmost;
        }

        private async void CopyMenu_Click(object sender, RoutedEventArgs e)
        {
            await RunJobAsync(async token =>
            {
                using (Bitmap image = await Task.Run(() => CreateBitmap(_image), token))
                {
                    token.ThrowIfCancellationRequested();
                    await Snapshot.SetClipboardImageCancellableAsync(image, token);
                }
                Notify("图片已复制到剪贴板");
            });
        }

        private async void SaveMenu_Click(object sender, RoutedEventArgs e)
        {
            await RunJobAsync(async token =>
            {
                token.ThrowIfCancellationRequested();
                var dialog = new SaveFileDialog
                {
                    Title = "保存贴图", Filter = "PNG 图片|*.png|JPEG 图片|*.jpg|BMP 图片|*.bmp",
                    FileName = "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png",
                    AddExtension = true, OverwritePrompt = true
                };
                bool? accepted;
                using (var cancellation = new ScreenshotSaveDialogCancellation(this, token))
                {
                    token.ThrowIfCancellationRequested();
                    accepted = dialog.ShowDialog(this);
                }
                token.ThrowIfCancellationRequested();
                if (accepted != true) return;
                using (Bitmap image = await Task.Run(() => CreateBitmap(_image), token))
                {
                    token.ThrowIfCancellationRequested();
                    await ScreenshotOcrController.SaveImageAsync(image, dialog.FileName, token);
                }
                Notify("图片已保存");
            });
        }

        private void RestoreMenu_Click(object sender, RoutedEventArgs e) => ChangeZoom(1, false);
        private void TopmostMenu_Click(object sender, RoutedEventArgs e) => Topmost = TopmostMenu.IsChecked;
        private async void CloseMenu_Click(object sender, RoutedEventArgs e) => await CloseAsync();

        // 先让出 UI，使 _operation 在进入原生模态框之前已经记录，关闭时始终能等待实际任务。
        internal Task RunJobAsync(Func<CancellationToken, Task> action)
        {
            Dispatcher.VerifyAccess();
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (_closing || _isActionBusy) return _operation;
            _isActionBusy = true;
            _operation = RunJobCoreAsync(action);
            return _operation;
        }

        private async Task RunJobCoreAsync(Func<CancellationToken, Task> action)
        {
            try
            {
                await Task.Yield();
                _lifetime.Token.ThrowIfCancellationRequested();
                await action(_lifetime.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Notify("贴图操作失败：" + ex.Message); }
            finally { _isActionBusy = false; }
        }

        internal Task CloseAsync()
        {
            Dispatcher.VerifyAccess();
            if (_closeOperation != null) return _closeOperation;
            _closing = true;
            _lifetime.Cancel();
            _closeOperation = CloseCoreAsync();
            return _closeOperation;
        }

        private async Task CloseCoreAsync()
        {
            // OnClosing 可能同步调用这里；不能在原 Closing 事件栈内再次 Close。
            await Task.Yield();
            if (IsVisible) Hide();
            await _operation;
            _allowClose = true;
            try { Close(); }
            finally { _lifetime.Dispose(); }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                _ = CloseAsync();
            }
            base.OnClosing(e);
        }

        private void Notify(string text)
        {
            if (!_closing) NotificationRequested?.Invoke(text);
        }

        private static Bitmap CreateBitmap(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                stream.Position = 0;
                using (var image = new Bitmap(stream)) return new Bitmap(image);
            }
        }

        internal static Rectangle ConstrainBounds(Rectangle proposed, Rectangle monitor)
        {
            int width = Math.Max(1, Math.Min(proposed.Width, monitor.Width));
            int height = Math.Max(1, Math.Min(proposed.Height, monitor.Height));
            int left = (int)Math.Max(monitor.Left, Math.Min((long)proposed.Left, (long)monitor.Left + monitor.Width - width));
            int top = (int)Math.Max(monitor.Top, Math.Min((long)proposed.Top, (long)monitor.Top + monitor.Height - height));
            return new Rectangle(left, top, width, height);
        }

        private static Rectangle FindMonitor(Point point)
        {
            Rectangle[] monitors = ScreenshotScreenGeometry.GetMonitors();
            if (monitors.Length == 0) throw new InvalidOperationException("未能获取有效屏幕范围");
            Rectangle nearest = monitors[0];
            double distance = double.MaxValue;
            foreach (Rectangle monitor in monitors)
            {
                if (monitor.Contains(point)) return monitor;
                double dx = point.X - Math.Max((double)monitor.Left, Math.Min(point.X, (double)monitor.Right - 1));
                double dy = point.Y - Math.Max((double)monitor.Top, Math.Min(point.Y, (double)monitor.Bottom - 1));
                double current = dx * dx + dy * dy;
                if (current < distance) { nearest = monitor; distance = current; }
            }
            return nearest;
        }

        private Rectangle ReadBounds()
        {
            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
            {
                if (!GetWindowRect(new WindowInteropHelper(this).Handle, out NativeRect rect))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取贴图窗口位置");
                return new Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            }
        }

        private void ApplyBounds(Rectangle bounds)
        {
            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
            {
                if (!SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero,
                    bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0014))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法调整贴图窗口位置");
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
