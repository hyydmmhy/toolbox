using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ToolboxApp.Utils
{
    public partial class ScreenshotActionToolbarWindow : Window
    {
        private readonly RegionSelectionSession _session;
        private System.Drawing.Rectangle _selection;
        private System.Drawing.Rectangle[] _monitors;
        private System.Drawing.Point _releasePoint;
        private bool _allowClose, _positioning;

        internal ScreenshotActionToolbarWindow(RegionSelectionSession session)
        {
            InitializeComponent();
            _session = session;
            Loaded += (sender, args) => PositionToolbar();
            SizeChanged += (sender, args) => PositionToolbar();
            PreviewKeyDown += (sender, args) =>
            {
                if (_session.HandleKey(args.Key, Keyboard.Modifiers)) args.Handled = true;
            };
            PreviewMouseRightButtonDown += (sender, args) =>
            {
                _session.RightClick();
                args.Handled = true;
            };
            Closing += OnToolbarClosing;
        }

        internal void ShowAt(System.Drawing.Rectangle selection, System.Drawing.Point releasePoint,
            System.Drawing.Rectangle[] monitors)
        {
            _selection = selection;
            _releasePoint = releasePoint;
            _monitors = monitors;
            var monitor = ScreenshotToolbarPlacement.MonitorFor(selection, releasePoint, monitors);
            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
            {
                IntPtr handle = new WindowInteropHelper(this).EnsureHandle();
                SetWindowPos(handle, new IntPtr(-1), monitor.Left + 8, monitor.Top + 8, 0, 0, 0x0011);
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                MaxWidth = Math.Max(80, (monitor.Width - 16) / scale);
                if (!IsVisible) Show();
            }
            PositionToolbar();
            Dispatcher.BeginInvoke(new Action(PositionToolbar), DispatcherPriority.Loaded);
            Activate();
            Focus();
        }

        internal void SetPresentation(bool busy, bool recognizing, bool cancelRequested, bool closing, string status, bool annotating)
        {
            CopyButton.IsEnabled = RecognizeButton.IsEnabled = PinButton.IsEnabled = SaveButton.IsEnabled =
                MarkButton.IsEnabled = ReselectButton.IsEnabled = !busy && !closing;
            if (annotating)
            {
                MarkButton.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "ThemeToolbarActiveBackgroundBrush");
                MarkButton.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "ThemeToolbarActiveForegroundBrush");
            }
            else
            {
                MarkButton.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
                MarkButton.ClearValue(System.Windows.Controls.Control.ForegroundProperty);
            }
            CancelActionButton.Visibility = busy && recognizing ? Visibility.Visible : Visibility.Collapsed;
            CancelActionButton.IsEnabled = !cancelRequested && !closing;
            CloseButton.IsEnabled = !closing;
            string message = status ?? "";
            bool error = message.IndexOf("失败", StringComparison.Ordinal) >= 0 ||
                message.IndexOf("未识别", StringComparison.Ordinal) >= 0 || message.IndexOf("被占用", StringComparison.Ordinal) >= 0;
            StatusTooltipText.Text = message;
            StatusIndicator.Visibility = busy || closing || error ? Visibility.Visible : Visibility.Collapsed;
            BusySpinner.Visibility = busy || closing ? Visibility.Visible : Visibility.Collapsed;
            StatusGlyph.Visibility = !busy && !closing && error ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void CloseForSession()
        {
            _allowClose = true;
            Close();
        }

        // 在选区遮罩上点击/绘制时，保持操作栏位于遮罩之上且不被遮挡。
        internal void BringToFront()
        {
            if (!IsVisible) return;
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
                SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013);
        }

        private void PositionToolbar()
        {
            if (_positioning || _monitors == null || ActualWidth <= 0 || ActualHeight <= 0) return;
            _positioning = true;
            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                var size = new System.Drawing.Size((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX),
                    (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
                var position = ScreenshotToolbarPlacement.Position(_selection, _releasePoint, _monitors, size);
                using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
                    SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), position.X, position.Y, 0, 0, 0x0011);
            }
            finally { _positioning = false; }
        }

        private void OnToolbarClosing(object sender, CancelEventArgs args)
        {
            if (_allowClose) return;
            args.Cancel = true;
            _session.Cancel();
        }

        private void Copy_Click(object sender, RoutedEventArgs args) => _session.ExecuteAction(ScreenshotAction.CopyImage);
        private void Recognize_Click(object sender, RoutedEventArgs args) => _session.ExecuteAction(ScreenshotAction.RecognizeText);
        private void Pin_Click(object sender, RoutedEventArgs args) => _session.ExecuteAction(ScreenshotAction.PinImage);
        private void Save_Click(object sender, RoutedEventArgs args) => _session.ExecuteAction(ScreenshotAction.SaveImage);
        private void Mark_Click(object sender, RoutedEventArgs args) => _session.ToggleAnnotation();
        private void Reselect_Click(object sender, RoutedEventArgs args) => _session.Reselect();
        private void CancelAction_Click(object sender, RoutedEventArgs args) => _session.CancelCurrentAction();
        private void Close_Click(object sender, RoutedEventArgs args) => _session.Cancel();

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
            int width, int height, uint flags);
    }
}
