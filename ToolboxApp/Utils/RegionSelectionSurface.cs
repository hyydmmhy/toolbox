using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ToolboxApp.Utils
{
    // 独立绘制层更新选框，不再修改布局属性。
    public sealed class RegionSelectionSurface : FrameworkElement
    {
        private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(105, 0, 0, 0)));
        private static readonly Brush Blue = Frozen(new SolidColorBrush(Color.FromRgb(47, 128, 237)));
        private static readonly Brush MarkRed = Frozen(new SolidColorBrush(Color.FromRgb(229, 57, 53)));
        private static readonly Brush LabelBackground = Frozen(new SolidColorBrush(Color.FromArgb(235, 30, 30, 30)));
        private static readonly Pen BorderPen = Frozen(new Pen(Blue, 2.5));
        private readonly List<System.Drawing.Rectangle> _marks = new List<System.Drawing.Rectangle>();
        private System.Drawing.Rectangle _monitor, _selection;
        private System.Drawing.Rectangle? _draftMark;
        private FormattedText _sizeText;
        private string _size;

        private static T Frozen<T>(T value) where T : Freezable { value.Freeze(); return value; }

        internal void SetAnnotations(IReadOnlyList<System.Drawing.Rectangle> marks, System.Drawing.Rectangle? draft)
        {
            bool same = _draftMark == draft && marks != null && _marks.Count == marks.Count;
            if (same)
            {
                for (int index = 0; index < marks.Count; index++)
                    if (_marks[index] != marks[index]) { same = false; break; }
            }
            if (same) return;
            _marks.Clear();
            if (marks != null) _marks.AddRange(marks);
            _draftMark = draft;
            InvalidateVisual();
        }

        internal void SetSelection(System.Drawing.Rectangle monitor, System.Drawing.Rectangle selection)
        {
            _monitor = monitor;
            if (_selection == selection && _sizeText != null) return;
            _selection = selection;
            string size = selection.Width + " × " + selection.Height + " px";
            if (size != _size)
            {
                _size = size;
                _sizeText = new FormattedText(size, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 13, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = RenderSize.Width, height = RenderSize.Height;
            if (width <= 0 || height <= 0 || _monitor.Width <= 0 || _monitor.Height <= 0) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
            double sx = width / _monitor.Width, sy = height / _monitor.Height;
            var visible = System.Drawing.Rectangle.Intersect(_monitor, _selection);
            if (visible.Width <= 0 || visible.Height <= 0)
            {
                dc.DrawRectangle(Shade, null, new Rect(0, 0, width, height));
                return;
            }
            var hole = new Rect((visible.Left - _monitor.Left) * sx, (visible.Top - _monitor.Top) * sy,
                visible.Width * sx, visible.Height * sy);
            DrawShade(dc, new Rect(0, 0, width, hole.Top));
            DrawShade(dc, new Rect(0, hole.Bottom, width, Math.Max(0, height - hole.Bottom)));
            DrawShade(dc, new Rect(0, hole.Top, hole.Left, hole.Height));
            DrawShade(dc, new Rect(hole.Right, hole.Top, Math.Max(0, width - hole.Right), hole.Height));
            var selection = new Rect((_selection.Left - _monitor.Left) * sx, (_selection.Top - _monitor.Top) * sy,
                _selection.Width * sx, _selection.Height * sy);
            DrawMarks(dc, sx, sy);
            dc.DrawRectangle(null, BorderPen, selection);
            if (_sizeText != null)
            {
                double labelWidth = _sizeText.Width + 12, labelHeight = _sizeText.Height + 8;
                double x = Math.Max(4, Math.Min(hole.Left, width - labelWidth - 4));
                double y = hole.Top >= labelHeight + 6 ? hole.Top - labelHeight - 5 : Math.Min(height - labelHeight - 4, hole.Top + 7);
                dc.DrawRoundedRectangle(LabelBackground, null, new Rect(x, Math.Max(4, y), labelWidth, labelHeight), 2, 2);
                dc.DrawText(_sizeText, new Point(x + 6, Math.Max(4, y) + 4));
            }
        }

        private void DrawMarks(DrawingContext dc, double sx, double sy)
        {
            if (_marks.Count == 0 && !_draftMark.HasValue) return;
            var pen = new Pen(MarkRed, Math.Max(1, 2 * sx));
            foreach (System.Drawing.Rectangle mark in _marks) DrawMark(dc, pen, mark, sx, sy);
            if (_draftMark.HasValue) DrawMark(dc, pen, _draftMark.Value, sx, sy);
        }

        private void DrawMark(DrawingContext dc, Pen pen, System.Drawing.Rectangle mark, double sx, double sy)
        {
            System.Drawing.Rectangle visible = System.Drawing.Rectangle.Intersect(_monitor, mark);
            if (visible.Width <= 0 || visible.Height <= 0) return;
            dc.DrawRectangle(null, pen, new Rect((mark.Left - _monitor.Left) * sx, (mark.Top - _monitor.Top) * sy,
                mark.Width * sx, mark.Height * sy));
        }

        private static void DrawShade(DrawingContext dc, Rect rectangle)
        { if (rectangle.Width > 0 && rectangle.Height > 0) dc.DrawRectangle(Shade, null, rectangle); }
    }
}
