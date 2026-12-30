using System;
using System.IO;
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

        static Point ReadPoint(Wire input)
        {
            double x = 0, y = 0;
            while (input.Next())
            {
                if (input.Field == 1) x = input.Number();
                else if (input.Field == 2) y = input.Number();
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
            var path = new StreamGeometry();
            Color color = Colors.Black;
            double width = 2;
            Point first = new Point();
            int n = 0;
            using (var ctx = path.Open())
            {
                while (input.Next())
                {
                    if (input.Field == 2)
                    {
                        if (++points > 3000000) throw new InvalidDataException("Too many ink points on one page.");
                        var point = ReadPoint(input.Message());
                        if (n++ == 0) ctx.BeginFigure(first = point, false, false);
                        else ctx.LineTo(point, true, true);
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
            }
            if (n == 0) return;
            if (++Count > 150000) throw new InvalidDataException("Too many strokes on one page.");
            var brush = new SolidColorBrush(color);
            width = Math.Max(0.25, Math.Min(width, 512));
            var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            Lines.Children.Add(n == 1
                ? new GeometryDrawing(brush, null, new EllipseGeometry(first, width / 2, width / 2))
                : new GeometryDrawing(null, pen, path));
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
