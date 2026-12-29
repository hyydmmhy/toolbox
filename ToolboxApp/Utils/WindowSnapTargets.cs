using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace ToolboxApp.Utils
{
    internal sealed class WindowSnapTargets
    {
        private const uint NextWindow = 2;
        private const uint FirstChild = 5;
        private const int ExtendedFrameBounds = 9;
        private const int Cloaked = 14;
        private const int MaximumRootWindows = 4096;
        private const int MaximumChildWindows = 2048;
        private const int MaximumDepth = 24;
        private const int MinimumControlSide = 4;
        private readonly Rectangle _desktopBounds;
        private readonly WindowRegion[] _windows;
        private readonly Rectangle[] _monitors;

        private sealed class WindowRegion
        {
            internal readonly Rectangle Bounds;
            internal readonly WindowRegion[] Children;
            internal readonly IntPtr Handle;

            internal WindowRegion(Rectangle bounds, WindowRegion[] children)
                : this(IntPtr.Zero, bounds, children) { }

            internal WindowRegion(IntPtr handle, Rectangle bounds, WindowRegion[] children)
            {
                Handle = handle;
                Bounds = bounds;
                Children = children;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maximumCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint color, out byte alpha, out uint flags);

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int GetFrameBounds(IntPtr window, int attribute, out NativeRect bounds, int size);

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int GetCloaked(IntPtr window, int attribute, out int value, int size);

        private WindowSnapTargets(Rectangle desktopBounds, WindowRegion[] windows, Rectangle[] monitors)
        {
            _desktopBounds = desktopBounds;
            _windows = windows;
            _monitors = monitors;
        }

        internal static WindowSnapTargets Capture(Rectangle desktopBounds)
        {
            IntPtr previous = IntPtr.Zero;
            try
            {
                // 子窗口 GetWindowRect 与 DWM 边界统一用物理坐标，完成后恢复 WPF 线程。
                try { previous = SetThreadDpiAwarenessContext(new IntPtr(-3)); }
                catch (EntryPointNotFoundException) { }
                return CaptureCore(desktopBounds);
            }
            finally
            {
                if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
            }
        }

        private static WindowSnapTargets CaptureCore(Rectangle desktopBounds)
        {
            var windows = new List<WindowRegion>();
            var monitors = new List<Rectangle>();
            if (desktopBounds.Width <= 0 || desktopBounds.Height <= 0)
                return new WindowSnapTargets(Rectangle.Empty, windows.ToArray(), monitors.ToArray());

            foreach (Rectangle screen in ScreenshotScreenGeometry.GetMonitors())
            {
                Rectangle bounds = Intersect(screen, desktopBounds);
                if (!bounds.IsEmpty) monitors.Add(bounds);
            }
            if (monitors.Count == 0) monitors.Add(desktopBounds);

            var visited = new HashSet<IntPtr>();
            var className = new StringBuilder(64);
            int remainingChildren = MaximumChildWindows;
            IntPtr window = GetTopWindow(IntPtr.Zero);
            // GetWindow 的 sibling 顺序就是 Z 序，先保存前面的窗口，避免命中被遮挡的后方窗口。
            while (window != IntPtr.Zero && visited.Count < MaximumRootWindows && visited.Add(window))
            {
                IntPtr next = GetWindow(window, NextWindow);
                if (IsWindowVisible(window) && !IsIconic(window) && !IsFullyTransparent(window) && !IsWindowCloaked(window))
                {
                    className.Clear();
                    GetClassName(window, className, className.Capacity);
                    string name = className.ToString();
                    if (!name.Equals("Progman", StringComparison.OrdinalIgnoreCase) &&
                        !name.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                    {
                        Rectangle bounds = ReadBounds(window, desktopBounds, true);
                        if (!bounds.IsEmpty)
                            windows.Add(new WindowRegion(window, bounds,
                                CaptureChildren(window, bounds, 0, ref remainingChildren)));
                    }
                }
                window = next;
            }
            return new WindowSnapTargets(desktopBounds, windows.ToArray(), monitors.ToArray());
        }

        internal Rectangle Find(Point physicalPoint) => HitTest(physicalPoint, out _, out _);

        internal Rectangle HitTest(Point physicalPoint, out IntPtr root, out Rectangle rootBounds)
        {
            root = IntPtr.Zero;
            rootBounds = Rectangle.Empty;
            if (!Contains(_desktopBounds, physicalPoint)) return Rectangle.Empty;
            foreach (var window in _windows)
            {
                if (!Contains(window.Bounds, physicalPoint)) continue;
                root = window.Handle;
                rootBounds = window.Bounds;
                Rectangle selected = window.Bounds;
                WindowRegion current = window;
                while (current != null)
                {
                    WindowRegion frontChild = null;
                    foreach (var child in current.Children)
                    {
                        if (!Contains(child.Bounds, physicalPoint)) continue;
                        frontChild = child;
                        break;
                    }
                    if (frontChild == null) break;
                    if (Area(frontChild.Bounds) < Area(selected)) selected = frontChild.Bounds;
                    current = frontChild;
                }
                return selected;
            }
            foreach (Rectangle monitor in _monitors)
                if (Contains(monitor, physicalPoint)) return monitor;
            return Rectangle.Empty;
        }

        internal IntPtr RootWindowAt(Point physicalPoint)
        {
            foreach (var window in _windows)
                if (Contains(window.Bounds, physicalPoint)) return window.Handle;
            return IntPtr.Zero;
        }

        internal Rectangle RootBoundsAt(Point physicalPoint)
        {
            foreach (var window in _windows)
                if (Contains(window.Bounds, physicalPoint)) return window.Bounds;
            return Rectangle.Empty;
        }

        private static WindowRegion[] CaptureChildren(IntPtr parent, Rectangle parentBounds, int depth, ref int remaining)
        {
            var children = new List<WindowRegion>();
            if (depth >= MaximumDepth || remaining <= 0) return children.ToArray();
            var visited = new HashSet<IntPtr>();
            IntPtr child = GetWindow(parent, FirstChild);
            while (child != IntPtr.Zero && remaining > 0 && visited.Add(child))
            {
                remaining--;
                IntPtr next = GetWindow(child, NextWindow);
                if (IsWindowVisible(child) && !IsFullyTransparent(child))
                {
                    Rectangle bounds = ReadBounds(child, parentBounds, false);
                    if (bounds.Width >= MinimumControlSide && bounds.Height >= MinimumControlSide)
                        children.Add(new WindowRegion(bounds, CaptureChildren(child, bounds, depth + 1, ref remaining)));
                }
                child = next;
            }
            // 达到枚举预算时仍保留顶层/父窗口，悬停会自然退回较大的可见区域。
            return children.ToArray();
        }

        private static Rectangle ReadBounds(IntPtr window, Rectangle clip, bool preferFrame)
        {
            NativeRect native = new NativeRect();
            bool available = preferFrame && GetFrameBounds(window, ExtendedFrameBounds, out native, Marshal.SizeOf<NativeRect>()) == 0;
            if ((!available || native.Right <= native.Left || native.Bottom <= native.Top) &&
                !GetWindowRect(window, out native)) return Rectangle.Empty;
            long width = (long)native.Right - native.Left;
            long height = (long)native.Bottom - native.Top;
            if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue) return Rectangle.Empty;
            return Intersect(new Rectangle(native.Left, native.Top, (int)width, (int)height), clip);
        }

        private static bool IsWindowCloaked(IntPtr window)
        {
            int value;
            return GetCloaked(window, Cloaked, out value, sizeof(int)) == 0 && value != 0;
        }

        private static bool IsFullyTransparent(IntPtr window)
        {
            uint color, flags;
            byte alpha;
            return GetLayeredWindowAttributes(window, out color, out alpha, out flags) && (flags & 2) != 0 && alpha == 0;
        }

        private static bool Contains(Rectangle bounds, Point point)
        {
            return bounds.Width > 0 && bounds.Height > 0 && point.X >= bounds.X && point.Y >= bounds.Y &&
                (long)point.X < (long)bounds.X + bounds.Width && (long)point.Y < (long)bounds.Y + bounds.Height;
        }

        private static long Area(Rectangle bounds) => (long)bounds.Width * bounds.Height;

        private static Rectangle Intersect(Rectangle first, Rectangle second)
        {
            if (first.Width <= 0 || first.Height <= 0 || second.Width <= 0 || second.Height <= 0) return Rectangle.Empty;
            long left = Math.Max((long)first.X, second.X);
            long top = Math.Max((long)first.Y, second.Y);
            long right = Math.Min((long)first.X + first.Width, (long)second.X + second.Width);
            long bottom = Math.Min((long)first.Y + first.Height, (long)second.Y + second.Height);
            if (right <= left || bottom <= top) return Rectangle.Empty;
            return new Rectangle((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        }
    }
}
