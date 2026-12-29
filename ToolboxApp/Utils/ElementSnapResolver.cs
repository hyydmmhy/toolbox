using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace ToolboxApp.Utils
{
    // 提供程序查询只在共享 MTA 线程执行，界面只读取不可变的边界缓存。
    internal sealed class ElementSnapResolver : IDisposable
    {
        private const int HoverDelayMilliseconds = 30;
        private const int HoverTolerance = 4;
        private const int MinimumQueryIntervalMilliseconds = 40;
        private const int QueryBudgetMilliseconds = 100;
        private const int MaximumNodes = 384;
        private const int MaximumDepth = 20;
        private const int MaximumCandidates = 1024;
        private const int MinimumSide = 4;
        private static readonly ResolverWorker Worker = new ResolverWorker();
        private readonly object _sync = new object();
        private Action<long, Point, Rectangle> _onResolved;
        private SnapRequest _latest;
        private long _sequence, _context;
        private bool _disposed;

        internal ElementSnapResolver(Action<long, Point, Rectangle> onResolved)
        {
            _onResolved = onResolved ?? throw new ArgumentNullException(nameof(onResolved));
        }

        internal bool TryGetCached(Point point, IntPtr rootWindow, Rectangle fallback, out Rectangle rectangle)
            => TryGetCached(point, rootWindow, fallback, out rectangle, out _);

        internal bool TryGetCached(Point point, IntPtr rootWindow, Rectangle fallback, out Rectangle rectangle, out bool isCell)
        {
            lock (_sync)
            {
                rectangle = Rectangle.Empty;
                isCell = false;
                if (_disposed || _latest == null || _latest.Window != rootWindow || _latest.Fallback != fallback) return false;
                Candidate candidate = Worker.ReadCache(this, _context, rootWindow, point, fallback);
                rectangle = candidate.Bounds;
                isCell = candidate.IsCell;
                return !rectangle.IsEmpty;
            }
        }

        // 4px 簇内保留停留起点；在途查询可继续为同一上下文生成多候选缓存。
        internal long Request(Point point, IntPtr rootWindow, Rectangle fallback)
        {
            lock (_sync)
            {
                if (_disposed) return 0;
                if (rootWindow == IntPtr.Zero || !Contains(fallback, point))
                {
                    CancelCore();
                    return 0;
                }
                long started = Stopwatch.GetTimestamp();
                Point anchor = point;
                bool sameContext = _latest != null && _latest.Window == rootWindow && _latest.Fallback == fallback;
                if (sameContext)
                {
                    Candidate cached = Worker.ReadCache(this, _context, rootWindow, point, fallback);
                    if (!cached.Bounds.IsEmpty && cached.CanReuse)
                    {
                        if (_latest.Point != point)
                            _latest = new SnapRequest(this, ++_sequence, _context, point, point, rootWindow, fallback, started);
                        Interlocked.Exchange(ref _latest.CompletedAt, started);
                        Worker.RemovePending(this);
                        return _latest.Id;
                    }
                    long completed = Interlocked.Read(ref _latest.CompletedAt);
                    if (_latest.Point == point && (completed == 0 || AgeMilliseconds(completed) < MinimumQueryIntervalMilliseconds))
                        return _latest.Id;
                    if (Math.Abs((long)point.X - _latest.Anchor.X) <= HoverTolerance &&
                        Math.Abs((long)point.Y - _latest.Anchor.Y) <= HoverTolerance)
                    {
                        started = _latest.HoverStarted;
                        anchor = _latest.Anchor;
                    }
                }
                else _context++;

                _latest = new SnapRequest(this, ++_sequence, _context, point, anchor, rootWindow, fallback, started);
                Worker.Enqueue(_latest);
                return _latest.Id;
            }
        }

        internal void Cancel() { lock (_sync) CancelCore(); }
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _onResolved = null;
                CancelCore();
            }
        }
        private void CancelCore()
        {
            _context++;
            _latest = null;
            Worker.Remove(this);
        }
        private bool IsContextCurrent(SnapRequest request)
        {
            lock (_sync) return !_disposed && _latest != null && _context == request.Context;
        }
        private void Publish(CandidateSnapshot snapshot)
        {
            Action<long, Point, Rectangle> callback;
            SnapRequest request;
            Rectangle rectangle;
            lock (_sync)
            {
                if (_disposed || _latest == null || _context != snapshot.Context) return;
                request = _latest;
                rectangle = Choose(snapshot.Candidates, request.Point, request.Fallback);
                if (rectangle.IsEmpty) return;
                Interlocked.Exchange(ref request.CompletedAt, Stopwatch.GetTimestamp());
                callback = _onResolved;
            }
            if (!IsContextCurrent(request)) return;
            try { callback?.Invoke(request.Id, request.Point, rectangle); }
            catch { /* 可选细化失败时继续使用窗口/像素范围。 */ }
        }

        private sealed class SnapRequest
        {
            internal readonly ElementSnapResolver Owner;
            internal readonly long Id, Context, HoverStarted;
            internal readonly Point Point, Anchor;
            internal readonly IntPtr Window;
            internal readonly Rectangle Fallback;
            internal long CompletedAt;
            internal SnapRequest(ElementSnapResolver owner, long id, long context, Point point, Point anchor,
                IntPtr window, Rectangle fallback, long started)
            {
                Owner = owner; Id = id; Context = context; Point = point; Anchor = anchor;
                Window = window; Fallback = fallback; HoverStarted = started;
            }
        }
        private struct Candidate
        {
            internal Rectangle Bounds;
            internal bool IsCell;
            internal bool IsBlock;
            internal bool CanReuse;
            internal Point ReusePoint;
        }
        private sealed class CandidateSnapshot
        {
            internal ElementSnapResolver Owner;
            internal long Context;
            internal IntPtr Window;
            internal Candidate[] Candidates;
        }
        private sealed class ListContext
        {
            internal readonly List<Rectangle> Headers = new List<Rectangle>();
            internal readonly List<Rectangle> Rows = new List<Rectangle>();
            internal readonly HashSet<string> ColumnIds = new HashSet<string>(StringComparer.Ordinal);
            internal readonly List<CellMember> Cells = new List<CellMember>();
        }
        private struct CellMember
        {
            internal string ColumnId;
            internal Rectangle Bounds;
        }
        private struct ElementNode
        {
            internal AutomationElement Element;
            internal int Depth;
            internal ListContext List;
            internal bool HeaderBranch;
            internal bool RowBranch;
            internal bool InsideHeaderColumn;
            internal AutomationElement AfterChild;
        }

        private sealed class ResolverWorker
        {
            private readonly object _sync = new object();
            private readonly AutoResetEvent _wake = new AutoResetEvent(false);
            private SnapRequest _pending;
            private CandidateSnapshot _cached;
            private long _lastQueryStarted;

            internal ResolverWorker()
            {
                var thread = new Thread(Run) { IsBackground = true, Name = "Toolbox UIA screenshot targets" };
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
            }
            internal void Enqueue(SnapRequest request)
            {
                lock (_sync) _pending = request;
                _wake.Set();
            }
            internal void Remove(ElementSnapResolver owner)
            {
                lock (_sync)
                {
                    if (_pending?.Owner == owner) _pending = null;
                    if (_cached?.Owner == owner) _cached = null;
                }
                _wake.Set();
            }
            internal void RemovePending(ElementSnapResolver owner)
            {
                lock (_sync) if (_pending?.Owner == owner) _pending = null;
            }
            internal Candidate ReadCache(ElementSnapResolver owner, long context, IntPtr window, Point point, Rectangle fallback)
            {
                CandidateSnapshot snapshot;
                lock (_sync) snapshot = _cached;
                if (snapshot == null || snapshot.Owner != owner || snapshot.Context != context || snapshot.Window != window)
                    return default;
                Candidate candidate = ChooseCandidate(snapshot.Candidates, point, fallback);
                candidate.CanReuse &= candidate.IsCell || candidate.ReusePoint == point;
                return candidate;
            }
            private void Run()
            {
                try { SetThreadDpiAwarenessContext(new IntPtr(-3)); }
                catch (EntryPointNotFoundException) { }
                while (true)
                {
                    SnapRequest request;
                    lock (_sync) request = _pending;
                    if (request == null) { _wake.WaitOne(); continue; }
                    double remaining = Math.Max(HoverDelayMilliseconds - AgeMilliseconds(request.HoverStarted),
                        MinimumQueryIntervalMilliseconds - AgeMilliseconds(_lastQueryStarted));
                    if (remaining > 0) { _wake.WaitOne((int)Math.Ceiling(remaining)); continue; }
                    lock (_sync)
                    {
                        if (!ReferenceEquals(_pending, request)) continue;
                        _pending = null;
                    }
                    if (!request.Owner.IsContextCurrent(request)) continue;
                    try
                    {
                        if (!RootIsVisible(request)) continue;
                        Candidate cached = ReadCache(request.Owner, request.Context, request.Window, request.Point, request.Fallback);
                        if (!cached.Bounds.IsEmpty && cached.CanReuse)
                        {
                            CandidateSnapshot snapshot;
                            lock (_sync) snapshot = _cached;
                            if (snapshot != null) request.Owner.Publish(snapshot);
                            continue;
                        }
                        _lastQueryStarted = Stopwatch.GetTimestamp();
                        List<Candidate> candidates = Resolve(request);
                        if (!RootIsVisible(request) || !request.Owner.IsContextCurrent(request) || candidates.Count == 0) continue;
                        CandidateSnapshot updated = Store(request, candidates);
                        request.Owner.Publish(updated);
                    }
                    catch { /* 不等待失效提供程序，界面保留已有选择。 */ }
                    finally { Interlocked.Exchange(ref request.CompletedAt, Stopwatch.GetTimestamp()); }
                }
            }
            private CandidateSnapshot Store(SnapRequest request, List<Candidate> candidates)
            {
                CandidateSnapshot previous;
                lock (_sync) previous = _cached;
                var merged = new Dictionary<Rectangle, Candidate>();
                foreach (Candidate item in candidates)
                {
                    Candidate candidate = item;
                    if (merged.TryGetValue(candidate.Bounds, out Candidate existing))
                    {
                        if (Priority(existing) > Priority(candidate)) continue;
                        if (existing.CanReuse && !candidate.CanReuse)
                        {
                            candidate.CanReuse = true;
                            candidate.ReusePoint = existing.ReusePoint;
                        }
                    }
                    merged[candidate.Bounds] = candidate;
                }
                if (previous != null && previous.Owner == request.Owner && previous.Context == request.Context)
                    foreach (Candidate old in previous.Candidates)
                        if (!merged.TryGetValue(old.Bounds, out Candidate current) || Priority(old) > Priority(current) ||
                            old.CanReuse && !current.CanReuse && Priority(old) == Priority(current))
                            merged[old.Bounds] = old;
                var result = new List<Candidate>();
                foreach (Candidate candidate in merged.Values)
                {
                    result.Add(candidate);
                    if (result.Count >= MaximumCandidates) break;
                }
                var snapshot = new CandidateSnapshot { Owner = request.Owner, Context = request.Context,
                    Window = request.Window, Candidates = result.ToArray() };
                lock (_sync) _cached = snapshot;
                return snapshot;
            }
        }

        private static List<Candidate> Resolve(SnapRequest request)
        {
            var result = new List<Candidate>();
            // 行/列合成的单元格只对资源管理器文件列表启用，其它程序按控件自身边界选择。
            bool explorer = IsExplorerWindow(request.Window);
            if (explorer)
            {
                foreach (Rectangle cell in NativeListViewSnap.FindCells(request.Point, request.Window, request.Fallback,
                    () => request.Owner.IsContextCurrent(request))) Add(result, cell, true, request.Fallback);
                if (!Choose(result.ToArray(), request.Point, request.Fallback).IsEmpty) return result;
            }

            var timer = Stopwatch.StartNew();
            try
            {
                var cache = new CacheRequest { TreeScope = TreeScope.Element };
                cache.Add(AutomationElement.BoundingRectangleProperty);
                cache.Add(AutomationElement.IsOffscreenProperty);
                cache.Add(AutomationElement.ControlTypeProperty);
                cache.Add(AutomationElement.AutomationIdProperty);
                IntPtr target = NativeListViewSnap.FindAutomationRoot(request.Window, request.Point,
                    () => request.Owner.IsContextCurrent(request));
                var root = AutomationElement.FromHandle(target)?.GetUpdatedCache(cache);
                if (root == null || root.Cached.IsOffscreen || !Contains(ReadBounds(root), request.Point)) return result;
                var walker = TreeWalker.RawViewWalker;
                var contexts = new List<ListContext>();
                ListContext rootContext = null;
                if (IsList(root.Cached.ControlType) && explorer) { rootContext = new ListContext(); contexts.Add(rootContext); }
                var nodes = new Stack<ElementNode>();
                var headers = new Stack<ElementNode>();
                nodes.Push(new ElementNode { Element = root, List = rootContext });
                AutomationElement textTarget = null;
                Rectangle textBounds = Rectangle.Empty;
                int visited = 1;
                bool completedTraversal = true;
                timer.Restart();
                while ((nodes.Count > 0 || headers.Count > 0) && CanContinue(request, timer, visited))
                {
                    ElementNode node = headers.Count > 0 ? headers.Pop() : nodes.Pop();
                    if (node.Depth >= MaximumDepth) { completedTraversal = false; continue; }
                    AutomationElement child = node.AfterChild == null ? walker.GetFirstChild(node.Element, cache) :
                        walker.GetNextSibling(node.AfterChild, cache);
                    if (child != null && !CanContinue(request, timer, visited)) { completedTraversal = false; break; }
                    if (child != null && CanContinue(request, timer, visited))
                    {
                        // 每次只处理一个同级节点，发现命中分支或表头后立即深入，
                        // 不让长列表的同级枚举先耗尽整轮查询预算。
                        var continuation = node;
                        continuation.AfterChild = child;
                        if (node.HeaderBranch) headers.Push(continuation);
                        else nodes.Push(continuation);
                        visited++;
                        Rectangle bounds = ReadBounds(child);
                        if (!child.Cached.IsOffscreen && bounds.Width >= MinimumSide && bounds.Height >= MinimumSide)
                        {
                            ControlType type = child.Cached.ControlType;
                            bool contains = Contains(bounds, request.Point);
                            ListContext context = node.List;
                            bool header = node.HeaderBranch || type == ControlType.Header || type == ControlType.HeaderItem;
                            if (IsControl(type)) Add(result, bounds, false, request.Fallback, IsBlock(type));
                            if (contains && IsList(type) && explorer) { context = new ListContext(); contexts.Add(context); }
                            bool headerColumn = context != null && !node.InsideHeaderColumn && (type == ControlType.HeaderItem ||
                                node.HeaderBranch && (type == ControlType.SplitButton || type == ControlType.Button));
                            bool row = type == ControlType.DataItem || type == ControlType.ListItem;
                            if (context != null)
                            {
                                string id = child.Cached.AutomationId;
                                if (headerColumn)
                                {
                                    context.Headers.Add(bounds);
                                    if (!string.IsNullOrEmpty(id)) context.ColumnIds.Add(id);
                                }
                                if (row) context.Rows.Add(bounds);
                                if (node.RowBranch && (type == ControlType.Edit || type == ControlType.Text) &&
                                    !string.IsNullOrEmpty(id)) context.Cells.Add(new CellMember { ColumnId = id, Bounds = bounds });
                            }
                            if (!headerColumn && (contains || header && context != null))
                            {
                                var next = new ElementNode { Element = child, Depth = node.Depth + 1,
                                    List = context, HeaderBranch = header, RowBranch = node.RowBranch || row,
                                    InsideHeaderColumn = node.InsideHeaderColumn || headerColumn };
                                if (header && context != null) headers.Push(next);
                                else nodes.Push(next);
                            }
                            if (contains && (type == ControlType.Text || type == ControlType.Edit || type == ControlType.Document) &&
                                (textBounds.IsEmpty || Area(bounds) < Area(textBounds)))
                            { textTarget = child; textBounds = bounds; }
                        }
                    }
                }
                foreach (ListContext context in contexts)
                {
                    foreach (CellMember cell in context.Cells)
                        if (context.ColumnIds.Contains(cell.ColumnId)) Add(result, cell.Bounds, true, request.Fallback);
                    context.Rows.Sort((left, right) => Contains(right, request.Point).CompareTo(Contains(left, request.Point)));
                    foreach (Rectangle row in context.Rows)
                        foreach (Rectangle column in context.Headers)
                            Add(result, Rectangle.Intersect(new Rectangle(column.Left, row.Top, column.Width, row.Height),
                                request.Fallback), true, request.Fallback);
                }
                if (textTarget != null && timer.ElapsedMilliseconds < QueryBudgetMilliseconds &&
                    request.Owner.IsContextCurrent(request)) AddTextLine(result, textTarget, textBounds, request);
                if (completedTraversal && nodes.Count == 0 && headers.Count == 0)
                    for (int index = 0; index < result.Count; index++)
                    {
                        Candidate candidate = result[index];
                        if (Contains(candidate.Bounds, request.Point))
                        {
                            candidate.CanReuse = true;
                            candidate.ReusePoint = request.Point;
                            result[index] = candidate;
                        }
                    }
            }
            catch { /* 部分提供程序只暴露窗口；保留已获取的候选。 */ }
            return result;
        }

        private static void AddTextLine(List<Candidate> candidates, AutomationElement element, Rectangle bounds,
            SnapRequest request)
        {
            try
            {
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out object pattern)) return;
                var range = ((TextPattern)pattern).RangeFromPoint(new System.Windows.Point(request.Point.X, request.Point.Y));
                if (range == null) return;
                range.ExpandToEnclosingUnit(System.Windows.Automation.Text.TextUnit.Line);
                var rectangles = range.GetBoundingRectangles();
                // 只接受真实覆盖鼠标的一条可见行，不将最近文字或分散行拼成新范围。
                if (rectangles.Length != 1) return;
                Rectangle line = ToRectangle(rectangles[0].X, rectangles[0].Y, rectangles[0].Width, rectangles[0].Height);
                if (line.Height > 96 || !Contains(line, request.Point) || !bounds.Contains(line)) return;
                Add(candidates, line, false, request.Fallback);
            }
            catch { }
        }
        private static bool IsControl(ControlType type)
            => type != ControlType.Window && type != ControlType.Pane && type != ControlType.Group &&
                type != ControlType.Custom && type != ControlType.List && type != ControlType.Table &&
                type != ControlType.DataGrid && type != ControlType.Tree && type != ControlType.Document &&
                type != ControlType.Header;
        private static bool IsList(ControlType type)
            => type == ControlType.List || type == ControlType.Table || type == ControlType.DataGrid;
        // 块级控件取整块边界，不再细化到内部文字笔画；嵌套块取最小的一块。
        private static bool IsBlock(ControlType type)
            => type == ControlType.ListItem || type == ControlType.DataItem || type == ControlType.TreeItem ||
                type == ControlType.MenuItem || type == ControlType.TabItem || type == ControlType.Button ||
                type == ControlType.SplitButton || type == ControlType.CheckBox || type == ControlType.RadioButton ||
                type == ControlType.Hyperlink || type == ControlType.ComboBox;
        private static void Add(List<Candidate> candidates, Rectangle rectangle, bool cell, Rectangle fallback, bool block = false)
        {
            if (candidates.Count >= MaximumCandidates || !IsRefinement(rectangle, fallback)) return;
            candidates.Add(new Candidate { Bounds = rectangle, IsCell = cell, IsBlock = block, CanReuse = cell });
        }
        private static int Priority(Candidate candidate) => candidate.IsCell ? 2 : candidate.IsBlock ? 1 : 0;
        private static Rectangle Choose(Candidate[] candidates, Point point, Rectangle fallback, bool cellsOnly = false)
            => ChooseCandidate(candidates, point, fallback, cellsOnly).Bounds;
        private static Candidate ChooseCandidate(Candidate[] candidates, Point point, Rectangle fallback, bool cellsOnly = false)
        {
            Candidate best = default;
            foreach (Candidate candidate in candidates)
            {
                if (cellsOnly && !candidate.IsCell || !Contains(candidate.Bounds, point) || !IsRefinement(candidate.Bounds, fallback)) continue;
                if (best.Bounds.IsEmpty || Priority(candidate) > Priority(best) ||
                    Priority(candidate) == Priority(best) && Area(candidate.Bounds) < Area(best.Bounds))
                    best = candidate;
            }
            return best;
        }
        private static bool CanContinue(SnapRequest request, Stopwatch timer, int visited)
            => visited < MaximumNodes && timer.ElapsedMilliseconds < QueryBudgetMilliseconds && request.Owner.IsContextCurrent(request);
        private static bool IsRefinement(Rectangle bounds, Rectangle fallback)
            => bounds.Width >= MinimumSide && bounds.Height >= MinimumSide &&
                bounds.Left >= fallback.Left && bounds.Top >= fallback.Top &&
                (long)bounds.X + bounds.Width <= (long)fallback.X + fallback.Width &&
                (long)bounds.Y + bounds.Height <= (long)fallback.Y + fallback.Height && Area(bounds) < Area(fallback);
        private static Rectangle ReadBounds(AutomationElement element)
        {
            var bounds = element.Cached.BoundingRectangle;
            return bounds.IsEmpty ? Rectangle.Empty : ToRectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }
        private static Rectangle ToRectangle(double x, double y, double width, double height)
        {
            double left = Math.Floor(x), top = Math.Floor(y), right = Math.Ceiling(x + width), bottom = Math.Ceiling(y + height);
            if (double.IsNaN(left) || double.IsNaN(top) || double.IsNaN(right) || double.IsNaN(bottom) ||
                double.IsInfinity(left) || double.IsInfinity(top) || double.IsInfinity(right) || double.IsInfinity(bottom) ||
                left < int.MinValue || top < int.MinValue || right > int.MaxValue || bottom > int.MaxValue ||
                right <= left || bottom <= top || right - left > int.MaxValue || bottom - top > int.MaxValue) return Rectangle.Empty;
            return new Rectangle((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        }
        private static bool Contains(Rectangle bounds, Point point)
            => bounds.Width > 0 && bounds.Height > 0 && point.X >= bounds.X && point.Y >= bounds.Y &&
                (long)point.X < (long)bounds.X + bounds.Width && (long)point.Y < (long)bounds.Y + bounds.Height;
        private static long Area(Rectangle bounds) => (long)bounds.Width * bounds.Height;
        private static double AgeMilliseconds(long started)
            => (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        private static IntPtr _explorerWindow;
        private static bool _explorerResult;
        private static bool IsExplorerWindow(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            // Resolve 只在单个 UIA 工作线程执行，根窗口句柄未变化时复用探测结果。
            if (window == _explorerWindow) return _explorerResult;
            bool result = false;
            try
            {
                uint processId;
                GetWindowThreadProcessId(window, out processId);
                if (processId != 0)
                    using (Process process = Process.GetProcessById((int)processId))
                        result = string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            _explorerWindow = window;
            _explorerResult = result;
            return result;
        }
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
        private static bool WindowIsVisible(IntPtr window)
            => window != IntPtr.Zero && IsWindow(window) && IsWindowVisible(window) && !IsIconic(window);
        private static bool RootIsVisible(SnapRequest request)
            => WindowIsVisible(request.Window) && GetWindowRect(request.Window, out NativeRect bounds) &&
                request.Point.X >= bounds.Left && request.Point.Y >= bounds.Top &&
                request.Point.X < bounds.Right && request.Point.Y < bounds.Bottom;
    }
}
