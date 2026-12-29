using System;
using System.Drawing;

namespace ToolboxApp.Utils
{
    // 只维护物理矩形和驻留时间；异步请求的窗口/代际校验由调用方负责。
    internal sealed class SnapSelectionTracker
    {
        private const int BoundaryTolerance = 3;
        private const int CoarseDwellMilliseconds = 50;
        private const int FineDwellMilliseconds = 45;
        private const int BoundaryDwellMilliseconds = 110;
        private const int LeaveGraceMilliseconds = 240;
        private Point _pointer;
        private Rectangle _coarse;
        private bool _initialized;
        private int _fineQuality;
        private bool _outsideFine;
        private long _outsideSince;
        private bool _hasPendingCoarse;
        private Rectangle _pendingCoarse;
        private long _coarseSince;
        private bool _hasPendingFine;
        private Rectangle _pendingFine;
        private int _pendingQuality;
        private long _fineSince;
        private bool _pendingIsUpgrade;
        private bool _pendingImmediate;
        private bool _pendingIsDeep;
        private long _deepSince;

        internal Rectangle Selection { get; private set; }
        internal bool HasFine { get; private set; }
        internal IntPtr Root { get; private set; }
        internal Rectangle RootBounds { get; private set; }
        internal bool NeedsTick => _hasPendingFine || _hasPendingCoarse || _outsideFine;

        internal void Update(Point pointer, IntPtr root, Rectangle rootBounds, Rectangle coarse, long nowMs)
        {
            // IntPtr.Zero 也是有效桌面上下文，不能用它代替“尚未初始化”。
            if (!IsValid(rootBounds)) rootBounds = IsValid(coarse) ? coarse : Rectangle.Empty;
            _pointer = pointer;
            bool newContext = !_initialized || Root != root || RootBounds != rootBounds;
            Root = root;
            RootBounds = rootBounds;
            _coarse = CoarseAtPointer(coarse);
            if (newContext)
            {
                _initialized = true;
                Selection = _coarse;
                HasFine = false;
                _fineQuality = 0;
                _outsideFine = false;
                _hasPendingCoarse = false;
                ClearPendingFine();
                return;
            }

            if (_hasPendingFine && !Contains(_pendingFine, _pointer)) ClearPendingFine();
            UpdatePendingDepth(nowMs);
            if (HasFine)
            {
                _hasPendingCoarse = false;
                if (!Contains(RootBounds, Selection))
                {
                    HasFine = false;
                    _fineQuality = 0;
                    _outsideFine = false;
                    Selection = _coarse;
                }
                else if (Contains(Selection, _pointer))
                    _outsideFine = false;
                else if (!_outsideFine)
                {
                    _outsideFine = true;
                    _outsideSince = nowMs;
                }
            }
            if (!HasFine) QueueCoarse(nowMs);
            Advance(nowMs);
        }

        internal void OfferFine(Rectangle candidate, long nowMs, int quality = 2, bool immediate = false)
        {
            Advance(nowMs);
            // 允许请求发出后鼠标移动；结果本身必须包含当前点，边带容差不用于接纳新候选。
            if (!_initialized || !IsValid(candidate) || !Contains(candidate, _pointer) ||
                !Contains(RootBounds, candidate)) return;
            quality = Math.Max(1, quality);
            bool insideFine = HasFine && Contains(Selection, _pointer);
            if (insideFine)
            {
                if (NearEqual(Selection, candidate))
                {
                    _fineQuality = Math.Max(_fineQuality, quality);
                    if (_hasPendingFine && _pendingQuality < _fineQuality) ClearPendingFine();
                    return;
                }
                if (quality < _fineQuality || quality == _fineQuality && Area(candidate) >= Area(Selection)) return;
            }

            if (_hasPendingFine && Contains(_pendingFine, _pointer))
            {
                if (NearEqual(_pendingFine, candidate))
                {
                    _pendingQuality = Math.Max(_pendingQuality, quality);
                    _pendingIsUpgrade |= HasFine && _pendingQuality > _fineQuality;
                    _pendingImmediate |= immediate;
                    UpdatePendingDepth(nowMs);
                    if (_pendingImmediate) Advance(nowMs);
                    return;
                }
                // 已有同一点的可靠/更小候选时，迟到的粗候选不能反复重置驻留时间。
                if (quality < _pendingQuality || quality == _pendingQuality && Area(candidate) >= Area(_pendingFine)) return;
            }

            _hasPendingFine = true;
            _pendingFine = candidate;
            _pendingQuality = quality;
            _fineSince = nowMs;
            _pendingIsUpgrade = HasFine && quality > _fineQuality;
            _pendingImmediate = immediate;
            _pendingIsDeep = false;
            UpdatePendingDepth(nowMs);
            if (_pendingImmediate) Advance(nowMs);
        }

        internal void Advance(long nowMs)
        {
            if (!_initialized) return;
            if (_hasPendingFine)
            {
                if (!Contains(_pendingFine, _pointer) || !Contains(RootBounds, _pendingFine))
                    ClearPendingFine();
                else if (HasFine && Contains(Selection, _pointer) &&
                    (NearEqual(Selection, _pendingFine) || _pendingQuality < _fineQuality ||
                        _pendingQuality == _fineQuality && Area(_pendingFine) >= Area(Selection)))
                {
                    if (NearEqual(Selection, _pendingFine)) _fineQuality = Math.Max(_fineQuality, _pendingQuality);
                    ClearPendingFine();
                }
                else
                {
                    UpdatePendingDepth(nowMs);
                    // 可信单元格的深处直接响应；边界仍等短驻留，避免相邻格之间的像素抖动。
                    bool ready = _pendingImmediate
                        ? _pendingIsDeep || Elapsed(nowMs, _fineSince) >= FineDwellMilliseconds
                        : _pendingIsUpgrade
                            ? Elapsed(nowMs, _fineSince) >= FineDwellMilliseconds
                            : _pendingIsDeep && Elapsed(nowMs, _deepSince) >= FineDwellMilliseconds ||
                                Elapsed(nowMs, _fineSince) >= BoundaryDwellMilliseconds;
                    if (ready)
                    {
                        Selection = _pendingFine;
                        _fineQuality = _pendingQuality;
                        HasFine = true;
                        _outsideFine = false;
                        _hasPendingCoarse = false;
                        ClearPendingFine();
                    }
                }
            }

            if (HasFine && _outsideFine && Elapsed(nowMs, _outsideSince) >= LeaveGraceMilliseconds)
            {
                Selection = _coarse;
                HasFine = false;
                _fineQuality = 0;
                _outsideFine = false;
                _hasPendingCoarse = false;
            }
            if (!HasFine && _hasPendingCoarse && Elapsed(nowMs, _coarseSince) >= CoarseDwellMilliseconds)
            {
                Selection = _pendingCoarse;
                _hasPendingCoarse = false;
            }
        }

        private void QueueCoarse(long nowMs)
        {
            if (Selection == _coarse)
            {
                _hasPendingCoarse = false;
                return;
            }
            if (_hasPendingCoarse && _pendingCoarse == _coarse) return;
            _hasPendingCoarse = true;
            _pendingCoarse = _coarse;
            _coarseSince = nowMs;
        }

        private Rectangle CoarseAtPointer(Rectangle coarse)
        {
            if (!Contains(RootBounds, _pointer)) return Rectangle.Empty;
            if (!IsValid(coarse) || !Contains(coarse, _pointer)) return RootBounds;
            if (Contains(RootBounds, coarse)) return coarse;
            return Rectangle.Intersect(RootBounds, coarse);
        }

        private void UpdatePendingDepth(long nowMs)
        {
            if (!_hasPendingFine) return;
            bool deep = IsDeepInside(_pendingFine, _pointer) &&
                (!HasFine || Contains(Selection, _pointer) || !ContainsInflated(Selection, _pointer, BoundaryTolerance));
            if (deep && !_pendingIsDeep) _deepSince = nowMs;
            _pendingIsDeep = deep;
        }

        private void ClearPendingFine()
        {
            _hasPendingFine = false;
            _pendingIsDeep = false;
            _pendingIsUpgrade = false;
            _pendingImmediate = false;
        }

        private static bool IsDeepInside(Rectangle rectangle, Point point) =>
            (long)point.X >= (long)rectangle.X + BoundaryTolerance &&
            (long)point.Y >= (long)rectangle.Y + BoundaryTolerance &&
            (long)point.X < (long)rectangle.X + rectangle.Width - BoundaryTolerance &&
            (long)point.Y < (long)rectangle.Y + rectangle.Height - BoundaryTolerance;

        private static bool ContainsInflated(Rectangle rectangle, Point point, int tolerance) =>
            IsValid(rectangle) && (long)point.X >= (long)rectangle.X - tolerance &&
            (long)point.Y >= (long)rectangle.Y - tolerance &&
            (long)point.X < (long)rectangle.X + rectangle.Width + tolerance &&
            (long)point.Y < (long)rectangle.Y + rectangle.Height + tolerance;

        private static bool NearEqual(Rectangle first, Rectangle second) =>
            Math.Abs((long)first.X - second.X) <= 1 && Math.Abs((long)first.Y - second.Y) <= 1 &&
            Math.Abs((long)first.X + first.Width - ((long)second.X + second.Width)) <= 1 &&
            Math.Abs((long)first.Y + first.Height - ((long)second.Y + second.Height)) <= 1;

        private static bool IsValid(Rectangle rectangle) => rectangle.Width > 0 && rectangle.Height > 0;
        private static long Area(Rectangle rectangle) => (long)rectangle.Width * rectangle.Height;
        private static long Elapsed(long nowMs, long sinceMs) => nowMs >= sinceMs ? nowMs - sinceMs : 0;

        private static bool Contains(Rectangle rectangle, Point point) => IsValid(rectangle) &&
            point.X >= rectangle.X && point.Y >= rectangle.Y &&
            (long)point.X < (long)rectangle.X + rectangle.Width &&
            (long)point.Y < (long)rectangle.Y + rectangle.Height;

        private static bool Contains(Rectangle outer, Rectangle inner) => IsValid(outer) && IsValid(inner) &&
            inner.X >= outer.X && inner.Y >= outer.Y &&
            (long)inner.X + inner.Width <= (long)outer.X + outer.Width &&
            (long)inner.Y + inner.Height <= (long)outer.Y + outer.Height;
    }
}
