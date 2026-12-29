using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ToolboxApp.Utils
{
    internal static class ScreenshotScreenGeometry
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref NativeRect bounds, IntPtr data);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out NativePoint point);

        // 仅同步使用此作用域；必须在创建它的线程释放，不能跨 await 持有。
        private sealed class DpiScope : IDisposable
        {
            private IntPtr _previous;
            private readonly int _threadId = Thread.CurrentThread.ManagedThreadId;

            internal DpiScope()
            {
                try { _previous = SetThreadDpiAwarenessContext(new IntPtr(-3)); }
                catch (EntryPointNotFoundException) { }
                catch (DllNotFoundException) { }
            }

            public void Dispose()
            {
                if (_previous == IntPtr.Zero) return;
                if (Thread.CurrentThread.ManagedThreadId != _threadId)
                    throw new InvalidOperationException("截图 DPI 作用域必须在原线程释放");
                IntPtr previous = Interlocked.Exchange(ref _previous, IntPtr.Zero);
                if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
            }
        }

        internal static IDisposable EnterPhysicalCoordinates() => new DpiScope();

        internal static Rectangle[] GetMonitors()
        {
            using (EnterPhysicalCoordinates())
            {
                var result = new List<Rectangle>();
                MonitorCallback callback = delegate (IntPtr monitor, IntPtr dc, ref NativeRect native, IntPtr data)
                {
                    long width = (long)native.Right - native.Left;
                    long height = (long)native.Bottom - native.Top;
                    if (width > 0 && height > 0 && width <= int.MaxValue && height <= int.MaxValue)
                    {
                        var bounds = new Rectangle(native.Left, native.Top, (int)width, (int)height);
                        if (!result.Contains(bounds)) result.Add(bounds);
                    }
                    return true;
                };
                if (EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero) && result.Count > 0)
                    return result.ToArray();

                // 无法枚举时仍可按虚拟桌面范围截图；不返回零尺寸或伪造的屏幕。
                Rectangle fallback = SystemInformation.VirtualScreen;
                return fallback.Width > 0 && fallback.Height > 0
                    ? new[] { fallback }
                    : Array.Empty<Rectangle>();
            }
        }

        internal static Rectangle GetDesktopBounds() => GetDesktopBounds(GetMonitors());

        // 一次截图复用同一批显示器边界，避免显示配置变化时二次枚举不一致。
        internal static Rectangle GetDesktopBounds(Rectangle[] monitors)
        {
            if (monitors == null) throw new ArgumentNullException(nameof(monitors));
            long left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
            bool found = false;
            foreach (Rectangle monitor in monitors)
            {
                if (monitor.Width <= 0 || monitor.Height <= 0) continue;
                left = Math.Min(left, monitor.Left);
                top = Math.Min(top, monitor.Top);
                right = Math.Max(right, (long)monitor.X + monitor.Width);
                bottom = Math.Max(bottom, (long)monitor.Y + monitor.Height);
                found = true;
            }
            if (!found) throw new InvalidOperationException("未能获取有效屏幕范围");
            long width = right - left, height = bottom - top;
            if (width > int.MaxValue || height > int.MaxValue || right > int.MaxValue || bottom > int.MaxValue)
                throw new InvalidOperationException("屏幕范围超出截图支持的尺寸");
            return new Rectangle((int)left, (int)top, (int)width, (int)height);
        }

        internal static Point GetCursorPosition()
        {
            using (EnterPhysicalCoordinates())
            {
                if (!GetCursorPos(out NativePoint point))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "无法读取鼠标位置");
                return new Point(point.X, point.Y);
            }
        }
    }
}
