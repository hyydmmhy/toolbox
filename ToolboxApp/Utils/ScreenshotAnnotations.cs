using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace ToolboxApp.Utils
{
    // 截图矩形标记：与截图操作栏/选框颜色保持一致，绘制到裁剪后的物理像素位图上。
    internal static class ScreenshotAnnotations
    {
        internal const int RectangleBorderThickness = 2;
        private static readonly Color MarkColor = Color.FromArgb(255, 229, 57, 53);

        internal static void DrawRectangleMarks(Bitmap bitmap, Rectangle selection, IReadOnlyList<Rectangle> marks)
        {
            if (bitmap == null || marks == null || marks.Count == 0) return;
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.None;
                graphics.PixelOffsetMode = PixelOffsetMode.None;
                using (var pen = new Pen(MarkColor, RectangleBorderThickness))
                {
                    pen.Alignment = PenAlignment.Inset;
                    foreach (Rectangle mark in marks)
                    {
                        Rectangle clipped = Rectangle.Intersect(selection, mark);
                        if (clipped.Width < 2 || clipped.Height < 2) continue;
                        graphics.DrawRectangle(pen, clipped.X - selection.X, clipped.Y - selection.Y,
                            clipped.Width - 1, clipped.Height - 1);
                    }
                }
            }
        }
    }
}
