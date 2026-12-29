using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ToolboxApp.Utils
{
    // 多屏共用物理坐标；输入保存最新位置，每帧刷新一次，拖选不访问 UIA。
    internal sealed class RegionSelectionSession : IDisposable
    {
        private readonly Rectangle _desktop;
        private readonly Rectangle[] _monitors;
        private readonly WindowSnapTargets _targets;
        private readonly Dispatcher _dispatcher;
        private readonly ElementSnapResolver _elements;
        private readonly PixelSnapDetector _pixels;
        private SnapSelectionTracker _snap = new SnapSelectionTracker();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly HashSet<long> _queries = new HashSet<long>();
        private readonly Queue<long> _queryOrder = new Queue<long>();
        private readonly List<Rectangle> _marks = new List<Rectangle>();
        private Point _start, _pointer, _markStart;
        private Rectangle? _draftMark;
        private bool _markPressed, _annotating;
        private IntPtr _queryRoot;
        private Rectangle _rootBounds, _coarse, _lastPixelCoarse;
        private Point? _lastPixelPoint;
        private long _lastMotion;
        private int _pixelEpoch;
        private bool _pixelBusy;
        private bool _dirty, _pressed, _manual, _disposed, _hasPointer;
        private enum InteractionState { Selecting, Selected, Busy, Completed }
        private InteractionState _state;
        private bool _interactive, _closeRequested;
        private Func<ScreenshotAction, Rectangle, IReadOnlyList<Rectangle>, System.Windows.Window, CancellationToken, Action<string>, Task<bool>> _execute;
        private CancellationToken _sessionToken;
        private CancellationTokenSource _actionCancellation;
        private Task _actionTask = Task.CompletedTask;
        private ScreenshotAction? _currentAction;
        private long _actionId;
        private string _status = "选择操作，或重新框选";
        private ScreenshotActionToolbarWindow _toolbar;
        private List<WpfRegionSelectWindow> _overlays;

        internal RegionSelectionSession(Rectangle desktop, Rectangle[] monitors, WindowSnapTargets targets)
            : this(desktop, monitors, targets, null) { }

        internal RegionSelectionSession(Rectangle desktop, Rectangle[] monitors, WindowSnapTargets targets, PixelSnapDetector pixels)
        {
            _desktop = desktop;
            _monitors = monitors;
            _targets = targets;
            _pixels = pixels;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _elements = new ElementSnapResolver((request, point, rectangle) =>
            {
                if (_disposed || _dispatcher.HasShutdownStarted) return;
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed || IsCompleted || !CanSelect || _pressed || !_queries.Contains(request)) return;
                    GetContext(out IntPtr root, out Rectangle rootBounds, out Rectangle coarse);
                    if (root != _queryRoot) return;
                    bool isCell = false;
                    if (_elements.TryGetCached(_pointer, root, coarse, out Rectangle current, out bool currentIsCell) &&
                        IsRefinement(current, rootBounds, coarse))
                    {
                        rectangle = current;
                        isCell = currentIsCell;
                    }
                    if (!IsRefinement(rectangle, rootBounds, coarse)) return;
                    // 返回点可以有小幅移动；只要当前鼠标仍在有效细框内，就接受几何结果。
                    _snap.Update(_pointer, root, rootBounds, coarse, _clock.ElapsedMilliseconds);
                    _snap.OfferFine(rectangle, _clock.ElapsedMilliseconds, 2, immediate: isCell);
                    _dirty = true;
                }), DispatcherPriority.Input);
            });
            CompositionTarget.Rendering += OnRendering;
        }

        internal Rectangle Selection { get; private set; }
        internal Point Pointer => _pointer;
        internal bool IsPressed => _pressed;
        internal bool IsInteractive => _interactive;
        internal bool IsSelectionLocked => _interactive && _state != InteractionState.Selecting && !IsCompleted;
        internal bool IsActionBusy => _interactive && _state == InteractionState.Busy;
        internal bool IsAnnotating => _annotating;
        internal bool IsMarking => _markPressed;
        internal Rectangle? DraftMark => _draftMark;
        internal IReadOnlyList<Rectangle> Marks => _marks;
        private bool CanSelect => !_interactive || _state == InteractionState.Selecting;
        internal bool IsCompleted { get; private set; }
        internal Rectangle? Result { get; private set; }
        internal event Action Changed;
        internal event Action<Rectangle?> Completed;

        internal void Move(Point point)
        {
            if (IsCompleted || _disposed || !CanSelect || _hasPointer && point == _pointer && !_dirty) return;
            if (!_hasPointer || point != _pointer) _lastMotion = _clock.ElapsedMilliseconds;
            _pointer = point;
            _hasPointer = true;
            if (_pressed) _manual |= IsDrag();
            _dirty = true;
        }

        internal void Begin(Point point)
        {
            if (IsCompleted || _disposed || !CanSelect) return;
            Move(point);
            Refresh();
            _start = _pointer;
            _pressed = true;
            _manual = false;
            // 交互截图的重选仍使用同一冻结图，保留已生成的控件边界缓存。
            if (!_interactive) _elements.Cancel();
            _queries.Clear();
            _queryOrder.Clear();
            _pixelEpoch++;
        }

        internal void End(Point point)
        {
            if (!_pressed || IsCompleted) return;
            _pointer = point;
            _manual |= IsDrag();
            Rectangle selected = _manual ? ManualRectangle() : Selection;
            _pressed = false;
            selected = Rectangle.Intersect(_desktop, selected);
            if (_interactive)
            {
                if (selected.Width >= 2 && selected.Height >= 2) LockSelection(selected, point);
                else { _manual = false; _dirty = true; Refresh(); }
            }
            else Complete(selected.Width >= 2 && selected.Height >= 2 ? selected : (Rectangle?)null);
        }

        internal void Cancel()
        {
            if (IsCompleted || _disposed) return;
            if (IsActionBusy)
            {
                _closeRequested = true;
                CancelActionToken();
                _status = "正在关闭，等待当前操作结束…";
                RefreshInteractivePresentation();
                return;
            }
            Complete(null);
        }
        private void OnRendering(object sender, EventArgs args) => Refresh();

        internal void Refresh()
        {
            long now = _clock.ElapsedMilliseconds;
            if (IsCompleted || _disposed || !CanSelect || !_hasPointer) return;
            if (!_dirty && !_snap.NeedsTick && !PixelProbeDue(now)) return;
            _dirty = false;
            Rectangle next = Selection;
            if (_pressed)
            {
                _manual |= IsDrag();
                if (_manual) next = ManualRectangle();
            }
            else
            {
                GetContext(out IntPtr root, out Rectangle rootBounds, out Rectangle coarse);
                if (root != _queryRoot || rootBounds != _rootBounds)
                {
                    // 桌面/工具栏下方无根窗口时不丢弃冻结缓存；切入其它窗口由 Request 自行换上下文。
                    if (!_interactive) _elements.Cancel();
                    _queries.Clear();
                    _queryOrder.Clear();
                    _queryRoot = root;
                    _rootBounds = rootBounds;
                    _pixelEpoch++;
                    _lastPixelPoint = null;
                }
                _coarse = coarse;
                _snap.Update(_pointer, root, rootBounds, coarse, now);
                if (root != IntPtr.Zero)
                {
                    bool cachedCell = false;
                    if (_elements.TryGetCached(_pointer, root, coarse, out Rectangle cached, out bool isCell) &&
                        IsRefinement(cached, rootBounds, coarse))
                    {
                        _snap.OfferFine(cached, now, 2, immediate: isCell);
                        cachedCell = isCell;
                    }
                    // 完整单元格缓存直接用于本帧，不再为每次鼠标移动排队查询原应用。
                    if (!cachedCell)
                    {
                        long request = _elements.Request(_pointer, root, coarse);
                        if (request != 0 && _queries.Add(request))
                        {
                            _queryOrder.Enqueue(request);
                            while (_queryOrder.Count > 128) _queries.Remove(_queryOrder.Dequeue());
                        }
                    }
                }
                _snap.Advance(now);
                next = _snap.Selection;
                if (PixelProbeDue(now)) _ = ProbePixelsAsync(_pointer, coarse, _pixelEpoch);
            }
            if (Selection != next)
            {
                Selection = next;
                Changed?.Invoke();
            }
        }

        private void GetContext(out IntPtr root, out Rectangle rootBounds, out Rectangle coarse)
        {
            root = IntPtr.Zero;
            rootBounds = Rectangle.Empty;
            coarse = _targets?.HitTest(_pointer, out root, out rootBounds) ?? Rectangle.Empty;
            if (coarse.IsEmpty)
                foreach (Rectangle monitor in _monitors)
                    if (monitor.Contains(_pointer)) { coarse = monitor; break; }
            if (rootBounds.IsEmpty) rootBounds = coarse;
        }

        private bool IsRefinement(Rectangle rectangle, Rectangle rootBounds, Rectangle coarse) =>
            rectangle.Width >= 4 && rectangle.Height >= 4 && rectangle.Contains(_pointer) &&
            rootBounds.Contains(rectangle) && coarse.Contains(rectangle) &&
            (long)rectangle.Width * rectangle.Height < (long)coarse.Width * coarse.Height;

        private bool PixelProbeDue(long now) => CanSelect && _pixels != null && !_pixelBusy && !_pressed && !_snap.HasFine &&
            now - _lastMotion >= 90 && _coarse.Width > 0 && _coarse.Height > 0 &&
            (!_lastPixelPoint.HasValue || _lastPixelCoarse != _coarse ||
             Math.Abs((long)_pointer.X - _lastPixelPoint.Value.X) > 3 || Math.Abs((long)_pointer.Y - _lastPixelPoint.Value.Y) > 3);

        private async Task ProbePixelsAsync(Point point, Rectangle fallback, int epoch)
        {
            _pixelBusy = true;
            _lastPixelPoint = point;
            _lastPixelCoarse = fallback;
            try
            {
                Rectangle? rectangle = await Task.Run(() => _pixels.Find(point, fallback));
                if (_disposed || IsCompleted || !CanSelect || _pressed || epoch != _pixelEpoch || !rectangle.HasValue) return;
                GetContext(out IntPtr root, out Rectangle rootBounds, out Rectangle coarse);
                if (!IsRefinement(rectangle.Value, rootBounds, coarse)) return;
                _snap.Update(_pointer, root, rootBounds, coarse, _clock.ElapsedMilliseconds);
                _snap.OfferFine(rectangle.Value, _clock.ElapsedMilliseconds, 1);
                _dirty = true;
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
            finally { _pixelBusy = false; }
        }

        private bool IsDrag() => Math.Abs((long)_pointer.X - _start.X) >= 3 || Math.Abs((long)_pointer.Y - _start.Y) >= 3;
        private Rectangle ManualRectangle() => Rectangle.Intersect(_desktop, Rectangle.FromLTRB(
            Math.Min(_start.X, _pointer.X), Math.Min(_start.Y, _pointer.Y),
            Math.Max(_start.X, _pointer.X), Math.Max(_start.Y, _pointer.Y)));

        private void LockSelection(Rectangle selected, Point releasePoint)
        {
            Selection = selected;
            _state = InteractionState.Selected;
            _pressed = false;
            _dirty = false;
            _queries.Clear();
            _queryOrder.Clear();
            _pixelEpoch++;
            _status = "选择操作；Enter 复制图片，Ctrl+O 识别文字，R 重新框选";
            if (_toolbar == null) _toolbar = new ScreenshotActionToolbarWindow(this);
            RefreshInteractivePresentation();
            _toolbar.ShowAt(selected, releasePoint, _monitors);
        }

        internal void ToggleAnnotation()
        {
            if (!_interactive || _state != InteractionState.Selected || _closeRequested || IsCompleted || _disposed) return;
            SetAnnotating(!_annotating);
        }

        private void SetAnnotating(bool annotating)
        {
            _annotating = annotating;
            _markPressed = false;
            _draftMark = null;
            _status = annotating ? "拖动鼠标绘制红色矩形，Ctrl+Z 撤销，ESC 退出标记" :
                "选择操作；Enter 复制图片，Ctrl+O 识别文字，R 重新框选";
            RefreshInteractivePresentation();
        }

        internal bool BeginMark(Point point)
        {
            if (!_interactive || _state != InteractionState.Selected || _closeRequested || IsCompleted || _disposed) return false;
            if (!_annotating || !Selection.Contains(point)) return false;
            _markStart = point;
            _markPressed = true;
            _draftMark = ClipMark(point, point);
            Changed?.Invoke();
            return true;
        }

        internal void UpdateMark(Point point)
        {
            if (!_markPressed) return;
            Rectangle next = ClipMark(_markStart, point);
            if (_draftMark == next) return;
            _draftMark = next;
            Changed?.Invoke();
        }

        internal void EndMark(Point point)
        {
            if (!_markPressed) return;
            Rectangle mark = ClipMark(_markStart, point);
            _markPressed = false;
            _draftMark = null;
            if (mark.Width >= 2 && mark.Height >= 2) _marks.Add(mark);
            Changed?.Invoke();
        }

        internal void CancelMark()
        {
            if (!_markPressed) return;
            _markPressed = false;
            _draftMark = null;
            Changed?.Invoke();
        }

        internal void UndoMark()
        {
            if (!_interactive || _state != InteractionState.Selected || _closeRequested || IsCompleted || _disposed) return;
            if (_marks.Count == 0) return;
            _marks.RemoveAt(_marks.Count - 1);
            Changed?.Invoke();
        }

        private Rectangle ClipMark(Point first, Point second)
        {
            Rectangle mark = Rectangle.FromLTRB(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
                Math.Max(first.X, second.X), Math.Max(first.Y, second.Y));
            return Rectangle.Intersect(Selection, mark);
        }

        internal void KeepToolbarOnTop()
        {
            if (!_interactive || _state != InteractionState.Selected || IsCompleted || _disposed) return;
            _toolbar?.BringToFront();
        }

        internal void Reselect()
        {
            if (!_interactive || _state != InteractionState.Selected || _closeRequested || IsCompleted || _disposed) return;
            _toolbar?.Hide();
            _state = InteractionState.Selecting;
            _snap = new SnapSelectionTracker();
            _queries.Clear();
            _queryOrder.Clear();
            _marks.Clear();
            _annotating = false;
            _markPressed = false;
            _draftMark = null;
            _pixelEpoch++;
            _lastPixelPoint = null;
            _pressed = _manual = false;
            _pointer = ScreenshotScreenGeometry.GetCursorPosition();
            _hasPointer = true;
            _lastMotion = _clock.ElapsedMilliseconds;
            _dirty = true;
            Refresh();
            ActivateOverlay(_pointer);
            Changed?.Invoke();
        }

        internal void ExecuteAction(ScreenshotAction action)
        {
            if (!_interactive || _state != InteractionState.Selected || _closeRequested || IsCompleted || _disposed) return;
            _annotating = false;
            _markPressed = false;
            _draftMark = null;
            _actionCancellation = CancellationTokenSource.CreateLinkedTokenSource(_sessionToken);
            _currentAction = action;
            _state = InteractionState.Busy;
            _status = action == ScreenshotAction.RecognizeText ? "正在识别文字…" :
                action == ScreenshotAction.SaveImage ? "请选择保存位置…" :
                action == ScreenshotAction.PinImage ? "正在贴到屏幕…" : "正在复制图片…";
            long id = ++_actionId;
            RefreshInteractivePresentation();
            _actionTask = RunActionAsync(action, Selection, _actionCancellation, id);
        }

        internal void CancelCurrentAction()
        {
            if (!IsActionBusy || _currentAction != ScreenshotAction.RecognizeText || _closeRequested) return;
            CancelActionToken();
            _status = "正在取消识别…";
            RefreshInteractivePresentation();
        }

        private void CancelActionToken()
        {
            try { _actionCancellation?.Cancel(); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }

        private async Task RunActionAsync(ScreenshotAction action, Rectangle selection,
            CancellationTokenSource cancellation, long id)
        {
            bool success = false;
            string reportedStatus = null;
            Rectangle[] marks = _marks.Count == 0 ? Array.Empty<Rectangle>() : _marks.ToArray();
            try
            {
                // 先保存 _actionTask，关闭/取消时才能等待真正持有裁剪位图的任务。
                await Task.Yield();
                cancellation.Token.ThrowIfCancellationRequested();
                Action<string> report = message =>
                {
                    Interlocked.Exchange(ref reportedStatus, message ?? "");
                    ReportActionStatus(id, cancellation, message);
                };
                success = await _execute(action, selection, marks, _toolbar, cancellation.Token, report);
                if (!success && !cancellation.IsCancellationRequested && Volatile.Read(ref reportedStatus) != null)
                    _status = Volatile.Read(ref reportedStatus);
                if (cancellation.IsCancellationRequested)
                {
                    success = false;
                    _status = action == ScreenshotAction.RecognizeText ? "已取消识别，可选择其他操作" : "已取消操作";
                }
            }
            catch (OperationCanceledException)
            {
                _status = action == ScreenshotAction.RecognizeText ? "已取消识别，可选择其他操作" : "已取消操作";
            }
            catch (Exception ex) { _status = "操作失败：" + ex.Message; }
            finally
            {
                _actionCancellation = null;
                _currentAction = null;
                cancellation.Dispose();
                if (!IsCompleted)
                {
                    if (_closeRequested) Complete(null);
                    else if (success) Complete(selection);
                    else
                    {
                        _state = InteractionState.Selected;
                        RefreshInteractivePresentation();
                    }
                }
            }
        }

        private void ReportActionStatus(long id, CancellationTokenSource cancellation, string message)
        {
            Action apply = () =>
            {
                if (_disposed || IsCompleted || _closeRequested || id != _actionId ||
                    !ReferenceEquals(_actionCancellation, cancellation) || cancellation.IsCancellationRequested) return;
                _status = message ?? "";
                RefreshInteractivePresentation();
            };
            if (_dispatcher.CheckAccess()) apply();
            else if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(apply, DispatcherPriority.Input);
        }

        private void RefreshInteractivePresentation()
        {
            _toolbar?.SetPresentation(IsActionBusy, _currentAction == ScreenshotAction.RecognizeText,
                _actionCancellation?.IsCancellationRequested == true, _closeRequested, _status, _annotating);
            Changed?.Invoke();
        }

        internal bool HandleKey(Key key, ModifierKeys modifiers)
        {
            if (key == Key.Escape)
            {
                if (_interactive && _annotating && _state == InteractionState.Selected)
                {
                    SetAnnotating(false);
                    return true;
                }
                Cancel();
                return true;
            }
            if (!_interactive || IsCompleted || _disposed) return false;
            if (key == Key.Z && modifiers == ModifierKeys.Control && _state == InteractionState.Selected && _marks.Count > 0)
            {
                if (IsActionBusy) return true;
                UndoMark();
                return true;
            }
            bool copy = key == Key.Enter || key == Key.C && modifiers == ModifierKeys.Control;
            bool recognize = key == Key.O && modifiers == ModifierKeys.Control;
            bool save = key == Key.S && modifiers == ModifierKeys.Control;
            bool pin = key == Key.F3 && modifiers == ModifierKeys.None;
            bool reselect = key == Key.R && modifiers == ModifierKeys.None;
            if (IsActionBusy) return copy || recognize || save || pin || reselect;
            if (reselect) { Reselect(); return true; }
            if (!copy && !recognize && !save && !pin) return false;
            if (_state == InteractionState.Selecting)
            {
                Refresh();
                if (_pressed || Selection.Width < 2 || Selection.Height < 2) return true;
                LockSelection(Selection, _pointer);
            }
            ExecuteAction(copy ? ScreenshotAction.CopyImage : recognize ? ScreenshotAction.RecognizeText :
                pin ? ScreenshotAction.PinImage : ScreenshotAction.SaveImage);
            return true;
        }

        internal void RightClick()
        {
            if (IsActionBusy) return;
            if (_interactive && _state == InteractionState.Selected && _annotating) { SetAnnotating(false); return; }
            if (_interactive && _state == InteractionState.Selected) Reselect();
            else Cancel();
        }

        private void ActivateOverlay(Point point)
        {
            if (_overlays == null || _overlays.Count == 0) return;
            WpfRegionSelectWindow active = _overlays[0];
            foreach (var window in _overlays)
                if (window.ScreenBounds.Contains(point)) { active = window; break; }
            active.Activate();
            active.Focus();
        }

        private void Complete(Rectangle? rectangle)
        {
            if (IsCompleted) return;
            IsCompleted = true;
            _state = InteractionState.Completed;
            _pressed = false;
            Result = rectangle;
            _elements.Cancel();
            Completed?.Invoke(rectangle);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelActionToken();
            _pixelEpoch++;
            CompositionTarget.Rendering -= OnRendering;
            _elements.Dispose();
        }

        internal static async Task RunInteractiveAsync(BitmapSource[] previews, Rectangle desktop,
            Rectangle[] monitors, WindowSnapTargets targets, CancellationToken token, PixelSnapDetector pixels,
            Func<ScreenshotAction, Rectangle, IReadOnlyList<Rectangle>, System.Windows.Window, CancellationToken, Action<string>, Task<bool>> execute,
            Rectangle? initialSelection = null)
        {
            if (execute == null) throw new ArgumentNullException(nameof(execute));
            if (previews == null || monitors == null || monitors.Length == 0 || previews.Length != monitors.Length)
                throw new ArgumentException("屏幕预览与显示器数量不一致");
            token.ThrowIfCancellationRequested();
            using (var session = new RegionSelectionSession(desktop, monitors, targets, pixels))
            {
                session._interactive = true;
                session._execute = execute;
                session._sessionToken = token;
                var windows = new List<WpfRegionSelectWindow>();
                session._overlays = windows;
                var completion = new TaskCompletionSource<Rectangle?>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.Completed += rectangle => completion.TrySetResult(rectangle);
                try
                {
                    for (int i = 0; i < monitors.Length; i++)
                        windows.Add(new WpfRegionSelectWindow(previews[i], monitors[i], session));
                    using (token.Register(() => session._dispatcher.BeginInvoke(new Action(session.Cancel))))
                    {
                        token.ThrowIfCancellationRequested();
                        Point cursor = ScreenshotScreenGeometry.GetCursorPosition();
                        foreach (var window in windows)
                        {
                            if (session.IsCompleted) break;
                            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates()) window.Show();
                        }
                        if (!session.IsCompleted)
                        {
                            session._pointer = cursor;
                            session._hasPointer = true;
                            Rectangle selected = initialSelection.HasValue ? Rectangle.Intersect(desktop, initialSelection.Value) : Rectangle.Empty;
                            if (selected.Width >= 2 && selected.Height >= 2) session.LockSelection(selected, cursor);
                            else
                            {
                                session.ActivateOverlay(cursor);
                                session.Move(cursor);
                                session._dirty = true;
                                session.Refresh();
                            }
                        }
                        await completion.Task;
                    }
                }
                finally
                {
                    session.Cancel();
                    await session._actionTask;
                    session._toolbar?.CloseForSession();
                    foreach (var window in windows) window.Close();
                }
            }
        }

        internal static async Task<Rectangle?> SelectAsync(BitmapSource[] previews, Rectangle desktop,
            Rectangle[] monitors, WindowSnapTargets targets, CancellationToken cancellationToken, PixelSnapDetector pixels = null)
        {
            using (var session = new RegionSelectionSession(desktop, monitors, targets, pixels))
            {
                var windows = new List<WpfRegionSelectWindow>();
                var completion = new TaskCompletionSource<Rectangle?>(TaskCreationOptions.RunContinuationsAsynchronously);
                session.Completed += rectangle => completion.TrySetResult(rectangle);
                try
                {
                    for (int i = 0; i < monitors.Length; i++)
                        windows.Add(new WpfRegionSelectWindow(previews[i], monitors[i], session));
                    using (cancellationToken.Register(() => session._dispatcher.BeginInvoke(new Action(session.Cancel))))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var cursor = ScreenshotScreenGeometry.GetCursorPosition();
                        WpfRegionSelectWindow active = null;
                        foreach (var window in windows)
                        {
                            if (session.IsCompleted) break;
                            // 创建 HWND 时限定该截图窗口使用每屏物理坐标，随后恢复主界面的 DPI 上下文。
                            using (ScreenshotScreenGeometry.EnterPhysicalCoordinates()) window.Show();
                            if (window.ScreenBounds.Contains(cursor)) active = window;
                        }
                        if (!session.IsCompleted)
                        {
                            (active ?? windows[0]).Activate();
                            session.Move(cursor);
                            session.Refresh();
                        }
                        return await completion.Task;
                    }
                }
                finally
                {
                    session.Cancel();
                    foreach (var window in windows) window.Close();
                }
            }
        }
    }
}
