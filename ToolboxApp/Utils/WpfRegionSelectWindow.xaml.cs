using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ToolboxApp.Utils
{
    public partial class WpfRegionSelectWindow : Window
    {
        private readonly RegionSelectionSession _session;
        private readonly bool _ownsSession;
        internal System.Drawing.Rectangle ScreenBounds { get; }
        public System.Drawing.Rectangle SelectionPhysical => _session.Result.GetValueOrDefault();
        public bool IsConfirmed => _session.Result.HasValue;

        public WpfRegionSelectWindow() : this(null, ScreenshotScreenGeometry.GetDesktopBounds(), null) { }

        internal WpfRegionSelectWindow(BitmapSource screenshot, System.Drawing.Rectangle monitor, RegionSelectionSession session)
        {
            InitializeComponent();
            ScreenBounds = monitor;
            _ownsSession = session == null;
            _session = session ?? new RegionSelectionSession(monitor, new[] { monitor }, null);
            ScreenImage.Source = screenshot;
            Topmost = true;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            _session.Changed += RefreshSelection;
            _session.Completed += OnCompleted;
            SourceInitialized += (sender, args) =>
            {
                PositionWindow();
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
            };
            Loaded += (sender, args) => { PositionWindow(); RefreshSelection(); };
            Closed += (sender, args) =>
            {
                _session.Cancel();
                _session.Changed -= RefreshSelection;
                _session.Completed -= OnCompleted;
                if (_ownsSession) _session.Dispose();
            };
        }

        private void PositionWindow()
        {
            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates())
                SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
                    ScreenBounds.Left, ScreenBounds.Top, ScreenBounds.Width, ScreenBounds.Height, 0x0010);
        }

        // 选区锁定后点击遮罩不抢占焦点，避免遮罩窗口激活后盖住截图操作栏。
        private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0021 && _session.IsSelectionLocked)
            {
                handled = true;
                return new IntPtr(3);
            }
            return IntPtr.Zero;
        }

        private void RefreshSelection()
        {
            SelectionDrawing.SetSelection(ScreenBounds, _session.Selection);
            SelectionDrawing.SetAnnotations(_session.Marks, _session.DraftMark);
            Cursor = _session.IsSelectionLocked && !_session.IsAnnotating ? Cursors.Arrow : Cursors.Cross;
            HintText.Text = _session.IsActionBusy ? "正在处理截图；可在工具栏取消识别或关闭" :
                _session.IsAnnotating ? "拖动鼠标绘制红色矩形标记，Ctrl+Z 撤销，右键或 ESC 退出标记" :
                _session.IsSelectionLocked ? "双击选区或 Enter 复制图片，Ctrl+O 识别文字，右键或 R 重新框选，ESC 关闭" :
                "悬停细选界面元素，单击确认；拖动可跨屏框选，右键或 ESC 取消";
        }
        private void OnCompleted(System.Drawing.Rectangle? rectangle) => Close();

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (_session.HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
            base.OnPreviewKeyDown(e);
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (e.Handled || IsButtonSource(e.OriginalSource as DependencyObject))
            { base.OnMouseDown(e); return; }
            if (e.ChangedButton == MouseButton.Right) _session.RightClick();
            else if (e.ChangedButton == MouseButton.Left)
            {
                var point = ScreenshotScreenGeometry.GetCursorPosition();
                if (_session.IsSelectionLocked)
                {
                    if (_session.IsAnnotating)
                    {
                        if (_session.BeginMark(point) && !CaptureMouse()) _session.CancelMark();
                    }
                    else if (!_session.IsActionBusy && e.ClickCount >= 2 && _session.Selection.Contains(point))
                        _session.ExecuteAction(ScreenshotAction.CopyImage);
                    _session.KeepToolbarOnTop();
                }
                else
                {
                    _session.Begin(point);
                    if (!CaptureMouse()) _session.Cancel();
                }
            }
            e.Handled = true;
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var point = ScreenshotScreenGeometry.GetCursorPosition();
            if (_session.IsMarking) _session.UpdateMark(point);
            else _session.Move(point);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || (!_session.IsPressed && !_session.IsMarking)) { base.OnMouseUp(e); return; }
            // 先结束共享按下状态，再关闭窗口/释放捕获，避免跨屏误取消。
            if (_session.IsMarking)
            {
                _session.EndMark(ScreenshotScreenGeometry.GetCursorPosition());
                ReleaseMouseCapture();
                e.Handled = true;
                return;
            }
            _session.End(ScreenshotScreenGeometry.GetCursorPosition());
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (_session.IsMarking) _session.CancelMark();
            else if (_session.IsPressed) _session.Cancel();
            base.OnLostMouseCapture(e);
        }

        private static bool IsButtonSource(DependencyObject source)
        {
            while (source != null)
            {
                if (source is ButtonBase) return true;
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            }
            return false;
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter,
            int x, int y, int width, int height, uint flags);
    }
}
