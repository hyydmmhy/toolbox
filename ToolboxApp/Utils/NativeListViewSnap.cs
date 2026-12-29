using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace ToolboxApp.Utils
{
    // 只读查询原 ListView 的 MSAA 行与其自身 Header，不发送跨进程指针。
    internal static class NativeListViewSnap
    {
        private const uint ClientObject = unchecked((uint)-4);
        private const uint GetListHeader = 0x101F;
        private const int MaximumWindows = 384;
        private const int MaximumColumns = 64;
        private const int MaximumRowHeight = 160;
        private const int MaximumVisibleRows = 64;
        private const int NeighborBudgetMilliseconds = 30;
        private const int MaximumCells = 1024;

        [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface AccessibleNode
        {
            [DispId(-5001)] int accChildCount { get; }
            [DispId(-5015)] void accLocation(out int left, out int top, out int width, out int height,
                [MarshalAs(UnmanagedType.Struct)] object child);
            [DispId(-5017)] [return: MarshalAs(UnmanagedType.Struct)] object accHitTest(int x, int y);
        }

        internal static List<Rectangle> FindCells(Point point, IntPtr rootWindow, Rectangle fallback,
            Func<bool> isCurrent)
        {
            var result = new List<Rectangle>();
            AccessibleNode list = null, header = null, hitObject = null;
            try
            {
                IntPtr listWindow = FindListView(rootWindow, point, isCurrent);
                if (listWindow == IntPtr.Zero || !isCurrent()) return result;
                if (SendMessageTimeout(listWindow, GetListHeader, IntPtr.Zero, IntPtr.Zero, 2, 80,
                    out IntPtr headerWindow) == IntPtr.Zero || headerWindow == IntPtr.Zero ||
                    GetParent(headerWindow) != listWindow || !IsWindowVisible(headerWindow)) return result;

                list = GetAccessible(listWindow);
                header = GetAccessible(headerWindow);
                if (list == null || header == null || !isCurrent()) return result;
                object hit = list.accHitTest(point.X, point.Y);
                int childId = hit is int id ? id : 0;
                Rectangle row;
                if (childId > 0) row = ReadBounds(list, childId);
                else
                {
                    hitObject = hit as AccessibleNode;
                    if (hitObject == null || ReferenceEquals(hitObject, list)) return result;
                    row = ReadBounds(hitObject, 0);
                }
                if (row.Height < 4 || row.Height > MaximumRowHeight ||
                    point.Y < row.Top || point.Y >= row.Bottom) return result;

                Rectangle body = fallback;
                if (GetClientRect(listWindow, out NativeRect client))
                {
                    var origin = new NativePoint();
                    if (ClientToScreen(listWindow, ref origin))
                        body = Rectangle.Intersect(body, new Rectangle(origin.X, origin.Y,
                            client.Right - client.Left, client.Bottom - client.Top));
                }
                if (GetWindowRect(headerWindow, out NativeRect headerBounds) && headerBounds.Bottom > body.Top)
                    body = Rectangle.Intersect(body, Rectangle.FromLTRB(body.Left, headerBounds.Bottom, body.Right, body.Bottom));
                if (body.IsEmpty || !body.Contains(point)) return result;

                var columns = new List<Rectangle>();
                int count = Math.Min(MaximumColumns, header.accChildCount);
                for (int index = 1; index <= count && isCurrent(); index++)
                {
                    Rectangle column = ReadBounds(header, index);
                    if (column.Width >= 4 && column.Height >= 4) columns.Add(column);
                }
                AddCells(row, columns, body, result);
                // 一次获取当前可见的相邻行，冻结图内跨行移动直接读取边界缓存。
                if (childId > 0)
                {
                    int total = list.accChildCount;
                    int before = Math.Min(MaximumVisibleRows, Math.Max(0, (row.Top - body.Top) / row.Height + 1));
                    int after = Math.Min(MaximumVisibleRows, Math.Max(0, (body.Bottom - row.Bottom) / row.Height + 1));
                    var timer = Stopwatch.StartNew();
                    for (int offset = 1; offset <= Math.Max(before, after) && isCurrent() &&
                        timer.ElapsedMilliseconds < NeighborBudgetMilliseconds && result.Count < MaximumCells; offset++)
                    {
                        for (int direction = -1; direction <= 1; direction += 2)
                        {
                            if (direction < 0 && offset > before || direction > 0 && offset > after) continue;
                            int index = childId + offset * direction;
                            if (index < 1 || index > total) continue;
                            Rectangle neighbor = ReadBounds(list, index);
                            if (neighbor.Height >= 4 && neighbor.Height <= MaximumRowHeight)
                                AddCells(neighbor, columns, body, result);
                        }
                    }
                }
            }
            catch { /* MSAA 不提供行或列时由 UIA/像素检测继续细化。 */ }
            finally
            {
                Release(hitObject);
                Release(header);
                Release(list);
            }
            return result;
        }

        private static void AddCells(Rectangle row, List<Rectangle> columns, Rectangle clip,
            List<Rectangle> cells)
        {
            foreach (Rectangle column in columns)
            {
                if (cells.Count >= MaximumCells) return;
                Rectangle cell = Rectangle.Intersect(new Rectangle(column.Left, row.Top, column.Width, row.Height), clip);
                if (cell.Width >= 4 && cell.Height >= 4) cells.Add(cell);
            }
        }

        internal static IntPtr FindAutomationRoot(IntPtr rootWindow, Point point, Func<bool> isCurrent)
        {
            IntPtr found = FindNativeWindow(rootWindow, point, isCurrent, false);
            return found == IntPtr.Zero ? rootWindow : found;
        }

        private static IntPtr FindListView(IntPtr rootWindow, Point point, Func<bool> isCurrent)
            => FindNativeWindow(rootWindow, point, isCurrent, true);

        private static IntPtr FindNativeWindow(IntPtr rootWindow, Point point, Func<bool> isCurrent, bool listOnly)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = long.MaxValue;
            int visited = 0;
            var watch = Stopwatch.StartNew();
            Func<IntPtr, bool> inspect = window =>
            {
                if (++visited > MaximumWindows || watch.ElapsedMilliseconds >= 35 || !isCurrent()) return false;
                if (!IsWindowVisible(window) || !GetWindowRect(window, out NativeRect bounds) ||
                    point.X < bounds.Left || point.X >= bounds.Right || point.Y < bounds.Top || point.Y >= bounds.Bottom)
                    return true;
                var name = new StringBuilder(96);
                GetClassName(window, name, name.Capacity);
                string className = name.ToString();
                if (className.IndexOf("SysListView32", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    !listOnly && (className.Equals("DirectUIHWND", StringComparison.OrdinalIgnoreCase) ||
                        className.Equals("ItemsView", StringComparison.OrdinalIgnoreCase)))
                {
                    long area = ((long)bounds.Right - bounds.Left) * ((long)bounds.Bottom - bounds.Top);
                    if (area > 0 && area < bestArea) { best = window; bestArea = area; }
                }
                return true;
            };
            if (inspect(rootWindow) && best == IntPtr.Zero)
                EnumChildWindows(rootWindow, (window, parameter) => inspect(window), IntPtr.Zero);
            return best;
        }

        private static AccessibleNode GetAccessible(IntPtr window)
        {
            Guid id = typeof(AccessibleNode).GUID;
            return AccessibleObjectFromWindow(window, ClientObject, ref id, out AccessibleNode node) >= 0 ? node : null;
        }

        private static Rectangle ReadBounds(AccessibleNode node, int child)
        {
            node.accLocation(out int left, out int top, out int width, out int height, child);
            if (width <= 0 || height <= 0 || (long)left + width > int.MaxValue || (long)top + height > int.MaxValue)
                return Rectangle.Empty;
            return new Rectangle(left, top, width, height);
        }

        private static void Release(object value)
        {
            if (value == null || !Marshal.IsComObject(value)) return;
            try { Marshal.ReleaseComObject(value); } catch { }
        }

        private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { internal int X, Y; }
        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr window, uint objectId, ref Guid id,
            [MarshalAs(UnmanagedType.Interface)] out AccessibleNode accessible);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int maximum);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rectangle);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);
        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr window);
    }
}
