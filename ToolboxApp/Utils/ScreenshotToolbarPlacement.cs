using System;
using System.Drawing;

namespace ToolboxApp.Utils
{
    internal static class ScreenshotToolbarPlacement
    {
        internal static Rectangle MonitorFor(Rectangle selection, Point releasePoint, Rectangle[] monitors)
        {
            if (monitors == null || monitors.Length == 0) throw new ArgumentException("没有可用显示器", nameof(monitors));
            foreach (Rectangle monitor in monitors)
                if (monitor.Contains(releasePoint)) return monitor;
            Rectangle best = monitors[0];
            long largest = -1;
            foreach (Rectangle monitor in monitors)
            {
                Rectangle intersection = Rectangle.Intersect(selection, monitor);
                long area = (long)Math.Max(0, intersection.Width) * Math.Max(0, intersection.Height);
                if (area > largest) { largest = area; best = monitor; }
            }
            return best;
        }

        internal static Point Position(Rectangle selection, Point releasePoint, Rectangle[] monitors, Size toolbar)
        {
            Rectangle monitor = MonitorFor(selection, releasePoint, monitors);
            const int gap = 8;
            Rectangle anchor = Rectangle.Intersect(selection, monitor);
            if (anchor.Width <= 0 || anchor.Height <= 0) anchor = selection;
            long x = (long)anchor.X + anchor.Width - toolbar.Width;
            long y = (long)anchor.Y + anchor.Height + gap;
            if (y + toolbar.Height > (long)monitor.Y + monitor.Height - gap)
                y = (long)anchor.Y - toolbar.Height - gap;
            long maxX = Math.Max((long)monitor.X, (long)monitor.X + monitor.Width - toolbar.Width - gap);
            long maxY = Math.Max((long)monitor.Y, (long)monitor.Y + monitor.Height - toolbar.Height - gap);
            long minX = Math.Min(maxX, (long)monitor.X + gap);
            long minY = Math.Min(maxY, (long)monitor.Y + gap);
            x = Math.Max(minX, Math.Min(maxX, x));
            y = Math.Max(minY, Math.Min(maxY, y));
            return new Point((int)x, (int)y);
        }
    }
}
