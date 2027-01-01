using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace CollaViewer
{
    // A length-delimited view into a single _dkDrawing block. Unknown fields
    // are skipped, and each submessage is bounded by its parent.
    sealed class Wire
    {
        readonly byte[] data;
        readonly int end;
        int pos;
        int type;
        public int Field { get; private set; }

        public Wire(byte[] bytes) : this(bytes, 0, bytes.Length) { }
        Wire(byte[] bytes, int start, int limit) { data = bytes; pos = start; end = limit; }

        int Take(int n)
        {
            if (n < 0 || n > end - pos) throw new InvalidDataException("Truncated drawing.");
            int start = pos;
            pos += n;
            return start;
        }

        ulong Varint()
        {
            ulong result = 0;
            for (int shift = 0; shift <= 63; shift += 7)
            {
                byte b = data[Take(1)];
                if (shift == 63 && b > 1) break;
                result |= (ulong)(b & 127) << shift;
                if (b < 128) return result;
            }
            throw new InvalidDataException("Invalid drawing integer.");
        }

        public bool Next()
        {
            if (pos == end) return false;
            uint key = checked((uint)Varint());
            Field = (int)(key >> 3);
            type = (int)(key & 7);
            if (Field == 0) throw new InvalidDataException("Invalid drawing field.");
            return true;
        }

        public Wire Message()
        {
            if (type != 2) throw new InvalidDataException("Expected a drawing record.");
            int start = Take(checked((int)Varint()));
            return new Wire(data, start, pos);
        }

        public double Number()
        {
            double n;
            if (type == 5) n = BitConverter.ToSingle(data, Take(4));
            else if (type == 1) n = BitConverter.ToDouble(data, Take(8));
            else throw new InvalidDataException("Expected a drawing coordinate.");
            if (!(Math.Abs(n) <= 1000000)) throw new InvalidDataException("Invalid drawing coordinate.");
            return n;
        }

        public void Skip()
        {
            switch (type)
            {
                case 0: Varint(); break;
                case 1: Take(8); break;
                case 2: Take(checked((int)Varint())); break;
                case 5: Take(4); break;
                default: throw new InvalidDataException("Unknown drawing encoding.");
            }
        }
    }

    sealed class Ink
    {
        public readonly DrawingGroup Lines = new DrawingGroup();
        public int Count { get; private set; }
        int points;

        static Point ReadPoint(Wire input, out double width)
        {
            double x = 0, y = 0;
            width = 0;
            while (input.Next())
            {
                if (input.Field == 1) x = input.Number();
                else if (input.Field == 2) y = input.Number();
                else if (input.Field == 3) width = input.Number();
                else input.Skip();
            }
            return new Point(x, y);
        }

        static Color ReadColor(Wire input)
        {
            byte[] rgba = { 0, 0, 0, 255 };
            while (input.Next())
            {
                if (input.Field <= 4)
                    rgba[input.Field - 1] = (byte)Math.Round(255 * Math.Max(0, Math.Min(1, input.Number())));
                else input.Skip();
            }
            return Color.FromArgb(rgba[3], rgba[0], rgba[1], rgba[2]);
        }

        void ReadStroke(Wire input)
        {
            var path = new List<Point>();
            var widths = new List<double>();
            Color color = Colors.Black;
            double width = 2;
            while (input.Next())
            {
                if (input.Field == 2)
                {
                    if (++points > 3000000) throw new InvalidDataException("Too many ink points on one page.");
                    double w;
                    path.Add(ReadPoint(input.Message(), out w));
                    widths.Add(w);
                }
                else if (input.Field == 3)
                {
                    var style = input.Message();
                    while (style.Next())
                    {
                        if (style.Field == 1) width = style.Number();
                        else if (style.Field == 2) color = ReadColor(style.Message());
                        else style.Skip();
                    }
                }
                else input.Skip();
            }
            if (path.Count == 0) return;
            if (++Count > 150000) throw new InvalidDataException("Too many strokes on one page.");
            var brush = new SolidColorBrush(color);
            width = Math.Max(0.25, Math.Min(width, 512));
            if (path.Count == 1)
                Lines.Children.Add(new GeometryDrawing(brush, null, new EllipseGeometry(path[0], width / 2, width / 2)));
            // Every point saves its own width. Most pens repeat one value, which a single line draws best.
            else if (widths.Min() > 0 && widths.Max() <= 512 && widths.Max() - widths.Min() > .01)
                Lines.Children.Add(new GeometryDrawing(brush, null, Outline(path, widths)));
            else
            {
                var line = new StreamGeometry();
                using (var ctx = line.Open())
                {
                    ctx.BeginFigure(path[0], false, false);
                    ctx.PolyLineTo(path.Skip(1).ToList(), true, true);
                }
                Lines.Children.Add(new GeometryDrawing(null, new Pen(brush, width) { LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line));
            }
        }

        // One filled shape, so a translucent stroke doesn't darken where its segments overlap.
        static Geometry Outline(List<Point> path, List<double> widths)
        {
            var shape = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = shape.Open())
            {
                for (int i = 0; i < path.Count; i++)
                {
                    double r = widths[i] / 2;
                    var p = path[i];
                    ctx.BeginFigure(new Point(p.X + r, p.Y), true, true);
                    ctx.ArcTo(new Point(p.X - r, p.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                    ctx.ArcTo(new Point(p.X + r, p.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                    if (i == 0) continue;
                    var q = path[i - 1];
                    var along = p - q;
                    if (along.Length < .001) continue;
                    along.Normalize();
                    var side = new Vector(-along.Y, along.X);
                    double s = widths[i - 1] / 2;
                    // Same winding as the circles, so overlaps stay filled.
                    ctx.BeginFigure(q - side * s, true, true);
                    ctx.PolyLineTo(new[] { p - side * r, p + side * r, q + side * s }, true, false);
                }
            }
            return shape;
        }

        public void Add(string block)
        {
            var input = new Wire(Convert.FromBase64String(block));
            while (input.Next())
            {
                if (input.Field == 1) ReadStroke(input.Message());
                else input.Skip();
            }
        }
    }
}
