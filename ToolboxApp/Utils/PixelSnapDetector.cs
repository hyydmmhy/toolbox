using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace ToolboxApp.Utils
{
    // 仅对冻结画面中的高置信封闭矩形作补充识别；控件树结果应由调用方优先使用。
    internal sealed class PixelSnapDetector
    {
        private const int HorizontalRadius = 512;
        private const int VerticalRadius = 320;
        private const int AxisCandidateLimit = 8;
        private const int RectangleBudget = 384;
        private const int MinimumWidth = 12;
        private const int MinimumHeight = 8;
        private readonly ushort[] _pixels;
        private readonly int _width, _height;
        private readonly Point _origin;
        private readonly Rectangle _bounds;

        private struct Candidate
        {
            internal int Coordinate, Span, Distance;
        }

        internal PixelSnapDetector(Bitmap bitmap, Point desktopOrigin)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            _width = bitmap.Width;
            _height = bitmap.Height;
            if (_width <= 0 || _height <= 0 || (long)desktopOrigin.X + _width > int.MaxValue ||
                (long)desktopOrigin.Y + _height > int.MaxValue)
                throw new ArgumentException("冻结画面的坐标或尺寸无效", nameof(bitmap));
            _origin = desktopOrigin;
            _bounds = new Rectangle(_origin, bitmap.Size);
            _pixels = new ushort[checked(_width * _height)];

            // RGB565 索引每像素两字节；构造结束后不再持有或访问调用方位图。
            Rectangle area = new Rectangle(0, 0, _width, _height);
            bool hasAlpha = Image.IsAlphaPixelFormat(bitmap.PixelFormat);
            BitmapData data = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[checked(_width * 4)];
                for (int y = 0; y < _height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (int x = 0; x < _width; x++)
                    {
                        int offset = x * 4;
                        int alpha = hasAlpha ? row[offset + 3] : 255;
                        // 透明输入按白底合成；真实桌面位图为不透明 RGB。
                        int blue = row[offset], green = row[offset + 1], red = row[offset + 2];
                        if (alpha != 255)
                        {
                            blue = (blue * alpha + 255 * (255 - alpha) + 127) / 255;
                            green = (green * alpha + 255 * (255 - alpha) + 127) / 255;
                            red = (red * alpha + 255 * (255 - alpha) + 127) / 255;
                        }
                        _pixels[y * _width + x] = (ushort)(((red >> 3) << 11) | ((green >> 2) << 5) | (blue >> 3));
                    }
                }
            }
            finally { bitmap.UnlockBits(data); }
        }

        internal Rectangle? Find(Point physical, Rectangle fallback, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fallback.Width < MinimumWidth || fallback.Height < MinimumHeight ||
                !_bounds.Contains(physical) || !fallback.Contains(physical)) return null;
            Rectangle clip = Rectangle.Intersect(_bounds, fallback);
            clip.Offset(-_origin.X, -_origin.Y);
            int px = physical.X - _origin.X, py = physical.Y - _origin.Y;
            var left = Collect(px, py, true, -1, clip, HorizontalRadius, cancellationToken);
            var right = Collect(px, py, true, 1, clip, HorizontalRadius, cancellationToken);
            var top = Collect(py, px, false, -1, clip, VerticalRadius, cancellationToken);
            var bottom = Collect(py, px, false, 1, clip, VerticalRadius, cancellationToken);
            if (left.Count == 0 || right.Count == 0 || top.Count == 0 || bottom.Count == 0) return null;

            var rectangles = new List<Rectangle>();
            long fallbackArea = (long)fallback.Width * fallback.Height;
            foreach (Candidate x1 in left)
            foreach (Candidate x2 in right)
            foreach (Candidate y1 in top)
            foreach (Candidate y2 in bottom)
            {
                int width = x2.Coordinate - x1.Coordinate, height = y2.Coordinate - y1.Coordinate;
                long area = (long)width * height;
                // 小字形的封闭洞与小图标在像素上难以区分，细小控件留给 UIA。
                if (width < MinimumWidth || height < MinimumHeight || area < 600 || Math.Max(width, height) < 32 ||
                    area > fallbackArea * 0.80)
                    continue;
                var rectangle = new Rectangle(x1.Coordinate, y1.Coordinate, width, height);
                if (clip.Contains(rectangle)) rectangles.Add(rectangle);
            }
            rectangles.Sort((a, b) => ((long)a.Width * a.Height).CompareTo((long)b.Width * b.Height));
            int tested = 0;
            foreach (Rectangle rectangle in rectangles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++tested > RectangleBudget) break;
                if (!ClosedRectangle(rectangle)) continue;
                Rectangle result = rectangle;
                result.Offset(_origin);
                if (result.Contains(physical) && fallback.Contains(result)) return result;
            }
            return null;
        }

        private List<Candidate> Collect(int coordinate, int along, bool vertical, int direction,
            Rectangle clip, int radius, CancellationToken token)
        {
            int minimum = Math.Max(1, vertical ? clip.Left : clip.Top);
            int maximum = Math.Min((vertical ? _width : _height) - 1, vertical ? clip.Right : clip.Bottom);
            int first = coordinate + (direction > 0 ? 1 : 0);
            int last = direction < 0 ? Math.Max(minimum, coordinate - radius) : Math.Min(maximum, coordinate + radius);
            int alongMinimum = vertical ? clip.Top : clip.Left;
            int alongMaximum = (vertical ? clip.Bottom : clip.Right) - 1;
            var candidates = new List<Candidate>();
            Candidate current = default;
            bool grouping = false;
            for (int edge = first; direction < 0 ? edge >= last : edge <= last; edge += direction)
            {
                if ((Math.Abs(edge - first) & 31) == 0) token.ThrowIfCancellationRequested();
                int support = 0, total = 0;
                for (int delta = -3; delta <= 3; delta++)
                {
                    int position = along + delta;
                    if (position < alongMinimum || position > alongMaximum) continue;
                    total++;
                    if (Edge(edge, position, vertical)) support++;
                }
                bool possible = total >= 3 && support >= 3 && support * 2 >= total;
                if (!possible) continue;
                int span = LineSpan(edge, along, vertical, alongMinimum, alongMaximum);
                if (span < (vertical ? MinimumHeight - 2 : MinimumWidth - 2)) continue;
                if (grouping && Math.Abs(edge - current.Coordinate) <= 3)
                {
                    // 同一条边框的内外两次跳变合并，使用远离点的一侧包含完整边框。
                    current.Coordinate = edge;
                    current.Span = Math.Max(current.Span, span);
                    current.Distance = Math.Abs(edge - coordinate);
                    candidates[candidates.Count - 1] = current;
                }
                else
                {
                    current = new Candidate { Coordinate = edge, Span = span, Distance = Math.Abs(edge - coordinate) };
                    candidates.Add(current);
                    grouping = true;
                }
            }
            // 兼顾最近的内层框和较长的真实分割线，避免文字笔画挤满候选预算。
            candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            var chosen = new List<Candidate>(AxisCandidateLimit);
            for (int i = 0; i < Math.Min(4, candidates.Count); i++) chosen.Add(candidates[i]);
            candidates.Sort((a, b) => a.Span != b.Span ? b.Span.CompareTo(a.Span) : a.Distance.CompareTo(b.Distance));
            foreach (Candidate candidate in candidates)
            {
                if (chosen.Exists(value => value.Coordinate == candidate.Coordinate)) continue;
                chosen.Add(candidate);
                if (chosen.Count == AxisCandidateLimit) break;
            }
            return chosen;
        }

        private int LineSpan(int edge, int along, bool vertical, int minimum, int maximum)
        {
            int anchor = -1;
            for (int delta = 0; delta <= 3 && anchor < 0; delta++)
            {
                if (along - delta >= minimum && Edge(edge, along - delta, vertical)) anchor = along - delta;
                else if (along + delta <= maximum && Edge(edge, along + delta, vertical)) anchor = along + delta;
            }
            if (anchor < 0) return 0;
            int span = 1;
            for (int direction = -1; direction <= 1; direction += 2)
            {
                int gaps = 0;
                for (int distance = 1; distance <= 64; distance++)
                {
                    int position = anchor + distance * direction;
                    if (position < minimum || position > maximum) break;
                    if (Edge(edge, position, vertical)) { span++; gaps = 0; }
                    else if (++gaps > 1) break;
                }
            }
            return span;
        }

        private bool ClosedRectangle(Rectangle r)
        {
            if (!SupportedLine(r.Left, r.Top + 1, r.Bottom - 2, true) ||
                !SupportedLine(r.Right, r.Top + 1, r.Bottom - 2, true) ||
                !SupportedLine(r.Top, r.Left + 1, r.Right - 2, false) ||
                !SupportedLine(r.Bottom, r.Left + 1, r.Right - 2, false)) return false;
            return JoinedCorner(r.Left, r.Top, 1, 1) && JoinedCorner(r.Right, r.Top, -1, 1) &&
                JoinedCorner(r.Left, r.Bottom, 1, -1) && JoinedCorner(r.Right, r.Bottom, -1, -1);
        }

        private bool SupportedLine(int edge, int start, int end, bool vertical)
        {
            int length = end - start + 1;
            if (length < 1) return false;
            int count = Math.Min(96, length), support = 0, misses = 0, firstUniform = 0, lastUniform = 0;
            if (!Edge(edge, start + length / 2, vertical)) return false;
            ReadEdge(edge, start + length / 2, vertical, out ushort firstReference, out ushort lastReference);
            for (int i = 0; i < count; i++)
            {
                int position = start + (count == 1 ? 0 : (int)((long)i * (length - 1) / (count - 1)));
                ReadEdge(edge, position, vertical, out ushort first, out ushort last);
                if (ColorDistance(first, firstReference) <= 48) firstUniform++;
                if (ColorDistance(last, lastReference) <= 48) lastUniform++;
                if (Edge(edge, position, vertical)) { support++; misses = 0; }
                else if (++misses > 2) return false;
            }
            // 噪声/照片可能处处存在强跳变，真实边框或纯色面板还应有一侧沿边连续同色。
            return support * 100 >= count * 88 && Math.Max(firstUniform, lastUniform) * 100 >= count * 80;
        }

        private bool JoinedCorner(int x, int y, int dx, int dy)
        {
            bool horizontal = false, vertical = false;
            for (int distance = 1; distance <= 3; distance++)
            {
                horizontal |= Edge(y, x + dx * distance, false);
                vertical |= Edge(x, y + dy * distance, true);
            }
            return horizontal && vertical;
        }

        private bool Edge(int coordinate, int along, bool vertical)
        {
            int x = vertical ? coordinate : along, y = vertical ? along : coordinate;
            if (x < 0 || y < 0 || x >= _width || y >= _height || (vertical ? x == 0 : y == 0)) return false;
            ReadEdge(coordinate, along, vertical, out ushort first, out ushort last);
            return ColorDistance(first, last) >= 60;
        }

        private void ReadEdge(int coordinate, int along, bool vertical, out ushort first, out ushort last)
        {
            int x = vertical ? coordinate : along, y = vertical ? along : coordinate;
            first = _pixels[y * _width + x];
            last = _pixels[(vertical ? y : y - 1) * _width + (vertical ? x - 1 : x)];
        }

        private static int ColorDistance(ushort first, ushort last)
        {
            int red = Math.Abs((first >> 11) - (last >> 11)) * 8;
            int green = Math.Abs(((first >> 5) & 63) - ((last >> 5) & 63)) * 4;
            int blue = Math.Abs((first & 31) - (last & 31)) * 8;
            return red + green + blue;
        }
    }
}
