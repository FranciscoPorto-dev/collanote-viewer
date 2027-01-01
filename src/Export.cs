using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CollaViewer
{
    // Writes copies to a file the user picks. Notebooks are only ever read.
    static class Export
    {
        // Returns what the viewer can't draw, or null if the copy is complete.
        public static string ToPdf(string source, string title, string target, Action<int, int> progress, CancellationToken cancel)
        {
            string missing = null;
            Save(target, output => {
                var pdf = new PdfFile(output);
                int total = Notebook.Load(source, 0).Total, done = 0;
                // Compressing slides takes most of the time. Pages are still written in order.
                var sheets = Enumerable.Range(0, total).AsParallel().AsOrdered().WithCancellation(cancel)
                    .WithDegreeOfParallelism(Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1)))
                    .WithMergeOptions(ParallelMergeOptions.NotBuffered).Select(i => {
                        var page = Load(source, i);
                        if (page.Total != total) throw new IOException("The notebook changed during the export. Try again.");
                        return Tuple.Create(PdfFile.Prepare(page), page.Warning);
                    });
                try
                {
                    foreach (var sheet in sheets)
                    {
                        progress(++done, total);
                        cancel.ThrowIfCancellationRequested();
                        missing = missing ?? sheet.Item2;
                        pdf.Add(sheet.Item1);
                    }
                }
                catch (AggregateException ex) { throw ex.Flatten().InnerExceptions[0]; }
                pdf.Finish(title);
            });
            return missing;
        }

        public static string ToPng(string source, int index, string target)
        {
            var page = Load(source, index);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(PageArt.Raster(page, 2)));
            Save(target, png.Save);
            return page.Warning;
        }

        public static NotebookPage Load(string source, int index)
        {
            var page = Notebook.Load(source, index);
            if (page.Error != null) throw new InvalidDataException("Page " + (index + 1) + " couldn’t be read. " + page.Error);
            return page;
        }

        // A failed or cancelled export must not damage an existing file.
        static void Save(string target, Action<Stream> write)
        {
            string temp = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (var output = File.Create(temp)) write(output);
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    // A small PDF writer. Ink stays as vector lines, and imported PDF pages become images.
    sealed class PdfFile
    {
        const double Point = 595.28 / 1050;
        readonly Stream output;
        readonly List<long> offsets = new List<long> { 0, 0, 0 };
        readonly List<int> pages = new List<int>();
        long position;

        public PdfFile(Stream stream)
        {
            output = stream;
            Write("%PDF-1.7\n%");
            Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, 10 });
        }

        void Write(byte[] bytes) { output.Write(bytes, 0, bytes.Length); position += bytes.Length; }
        void Write(string text) { Write(Encoding.ASCII.GetBytes(text)); }
        static string N(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        void Object(int id, string body)
        {
            offsets[id] = position;
            Write(id + " 0 obj\n" + body + "\nendobj\n");
        }

        int Next() { offsets.Add(0); return offsets.Count - 1; }

        int Stream(string dictionary, byte[] data)
        {
            int id = Next();
            offsets[id] = position;
            Write(id + " 0 obj\n<< " + dictionary + " /Length " + data.Length + " >>\nstream\n");
            Write(data);
            Write("\nendstream\nendobj\n");
            return id;
        }

        static byte[] Zlib(byte[] data)
        {
            using (var memory = new MemoryStream())
            {
                memory.WriteByte(0x78);
                memory.WriteByte(0x9C);
                using (var deflate = new DeflateStream(memory, CompressionLevel.Optimal, true)) deflate.Write(data, 0, data.Length);
                uint a = 1, b = 0;
                foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                foreach (int shift in new[] { 8, 0 }) memory.WriteByte((byte)(b >> shift));
                foreach (int shift in new[] { 8, 0 }) memory.WriteByte((byte)(a >> shift));
                return memory.ToArray();
            }
        }

        static byte[] Encode(BitmapEncoder encoder, BitmapSource image)
        {
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var memory = new MemoryStream())
            {
                encoder.Save(memory);
                return memory.ToArray();
            }
        }

        // PDF readers understand PNG's compressed rows directly.
        static byte[] PngRows(byte[] png)
        {
            using (var rows = new MemoryStream())
            {
                for (int i = 8; i + 8 <= png.Length; )
                {
                    int length = png[i] << 24 | png[i + 1] << 16 | png[i + 2] << 8 | png[i + 3];
                    if (Encoding.ASCII.GetString(png, i + 4, 4) == "IDAT") rows.Write(png, i + 8, length);
                    i += length + 12;
                }
                return rows.ToArray();
            }
        }

        // Everything that can be worked out before a page has a place in the file.
        public sealed class Sheet
        {
            public double Width, Height;
            public string States, ImageInfo;
            public byte[] Content, Image;
        }

        static void AddImage(Sheet sheet, BitmapSource image)
        {
            var rgb = new FormatConvertedBitmap(image, PixelFormats.Rgb24, null, 0);
            var png = PngRows(Encode(new PngBitmapEncoder { Interlace = PngInterlaceOption.Off }, rgb));
            string shape = "/Type /XObject /Subtype /Image /Width " + rgb.PixelWidth + " /Height " + rgb.PixelHeight +
                " /ColorSpace /DeviceRGB /BitsPerComponent 8 ";
            // Text and slides compress well and stay lossless. Photos use JPEG instead.
            bool lossless = png.Length < rgb.PixelWidth * (long)rgb.PixelHeight / 3;
            sheet.Image = lossless ? png : Encode(new JpegBitmapEncoder { QualityLevel = 92 }, rgb);
            sheet.ImageInfo = shape + (lossless ? "/Filter /FlateDecode /DecodeParms << /Predictor 15 /Colors 3 /BitsPerComponent 8 /Columns " +
                rgb.PixelWidth + " >>" : "/Filter /DCTDecode");
        }

        static void Path(StringBuilder text, PathGeometry shape)
        {
            foreach (var figure in shape.Figures)
            {
                text.Append(N(figure.StartPoint.X)).Append(' ').Append(N(figure.StartPoint.Y)).Append(" m\n");
                foreach (var segment in figure.Segments)
                {
                    var line = segment as LineSegment;
                    var points = line != null ? new PointCollection { line.Point } : ((PolyLineSegment)segment).Points;
                    foreach (var p in points) text.Append(N(p.X)).Append(' ').Append(N(p.Y)).Append(" l\n");
                }
                if (figure.IsClosed) text.Append("h\n");
            }
        }

        static string Rgb(Color color)
        {
            return N(color.R / 255.0) + " " + N(color.G / 255.0) + " " + N(color.B / 255.0);
        }

        static void Stroke(StringBuilder text, Pen pen, Geometry line, SortedDictionary<byte, string> states)
        {
            var color = ((SolidColorBrush)pen.Brush).Color;
            states[color.A] = "";
            text.Append("/A").Append(color.A).Append(" gs ").Append(Rgb(color)).Append(" RG ").Append(N(pen.Thickness)).Append(" w\n");
            // Ink lines have no curves. Flattening them would drop every open figure.
            Path(text, PathGeometry.CreateFromGeometry(line));
            text.Append("S\n");
        }

        public static Sheet Prepare(NotebookPage page)
        {
            var result = new Sheet();
            double w = page.Paper.Width, h = page.Paper.Height;
            var text = new StringBuilder();
            var states = new SortedDictionary<byte, string>();
            // Paper coordinates start at the top left and PDF ones at the bottom left.
            string k = Point.ToString("0.######", CultureInfo.InvariantCulture);
            text.Append("q " + k + " 0 0 -" + k + " 0 ").Append(N(h * Point)).Append(" cm 1 J 1 j\n0 0 ").Append(N(w)).Append(' ').Append(N(h)).Append(" re W n\n");
            var grid = PageArt.Grid(page);
            if (grid != null) Stroke(text, PageArt.GridPen, grid, states);
            if (page.Pdf != null)
            {
                var sheet = PageArt.Sheet(page, PageArt.Limit(page.Paper, 2, 12000000));
                var at = PageArt.Fit(sheet, page.Paper);
                AddImage(result, sheet);
                text.Append("q ").Append(N(at.Width)).Append(" 0 0 ").Append(N(-at.Height)).Append(' ').Append(N(at.X)).Append(' ')
                    .Append(N(at.Bottom)).Append(" cm /Sheet Do Q\n");
            }
            foreach (GeometryDrawing stroke in page.Ink.Lines.Children)
            {
                if (stroke.Pen != null)
                {
                    Stroke(text, stroke.Pen, stroke.Geometry, states);
                    continue;
                }
                var color = ((SolidColorBrush)stroke.Brush).Color;
                states[color.A] = "";
                text.Append("/A").Append(color.A).Append(" gs ").Append(Rgb(color)).Append(" rg\n");
                Path(text, stroke.Geometry.GetFlattenedPathGeometry(.05, ToleranceType.Absolute));
                text.Append("f\n");
            }
            text.Append("Q\n");
            result.Width = w * Point;
            result.Height = h * Point;
            result.Content = Zlib(Encoding.ASCII.GetBytes(text.ToString()));
            result.States = string.Concat(states.Keys.Select(a => "/A" + a + " << /CA " + N(a / 255.0) + " /ca " + N(a / 255.0) + " >> "));
            return result;
        }

        public void Add(Sheet sheet)
        {
            string image = sheet.Image == null ? "" : " /XObject << /Sheet " + Stream(sheet.ImageInfo, sheet.Image) + " 0 R >>";
            int content = Stream("/Filter /FlateDecode", sheet.Content), id = Next();
            Object(id, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + N(sheet.Width) + " " + N(sheet.Height) + "] /Contents " +
                content + " 0 R /Resources << /ExtGState << " + sheet.States + ">>" + image + " >> >>");
            pages.Add(id);
        }

        public void Finish(string title)
        {
            Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
            Object(2, "<< /Type /Pages /Count " + pages.Count + " /Kids [" + string.Join(" ", pages.Select(p => p + " 0 R")) + "] >>");
            int info = Next();
            Object(info, "<< /Title <FEFF" + string.Concat(Encoding.BigEndianUnicode.GetBytes(title).Select(b => b.ToString("X2"))) +
                "> /Producer (CollaNote Viewer) >>");
            long table = position;
            Write("xref\n0 " + offsets.Count + "\n0000000000 65535 f \n");
            foreach (long offset in offsets.Skip(1)) Write(offset.ToString("0000000000") + " 00000 n \n");
            Write("trailer\n<< /Size " + offsets.Count + " /Root 1 0 R /Info " + info + " 0 R >>\nstartxref\n" + table + "\n%%EOF\n");
        }
    }

    // Loads each sheet only when the printer asks for it.
    sealed class NotebookPaginator : DocumentPaginator
    {
        readonly string source;
        readonly int first, count;
        readonly Rect area;

        public NotebookPaginator(string source, int first, int count, Size media, Rect printable)
        {
            this.source = source;
            this.first = first;
            this.count = count;
            PageSize = media;
            area = printable;
        }

        public override bool IsPageCountValid { get { return true; } }
        public override int PageCount { get { return count; } }
        public override Size PageSize { get; set; }
        public override IDocumentPaginatorSource Source { get { return null; } }

        public override DocumentPage GetPage(int number)
        {
            var page = Export.Load(source, first + number);
            bool turn = page.Paper.Width > page.Paper.Height != area.Width > area.Height;
            double w = turn ? page.Paper.Height : page.Paper.Width, h = turn ? page.Paper.Width : page.Paper.Height;
            double scale = Math.Min(area.Width / w, area.Height / h);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(area.X + (area.Width - w * scale) / 2, area.Y + (area.Height - h * scale) / 2));
                dc.PushTransform(new ScaleTransform(scale, scale));
                if (turn) dc.PushTransform(new MatrixTransform(0, 1, -1, 0, w, 0));
                PageArt.Draw(dc, page, PageArt.Sheet(page, PageArt.Limit(page.Paper, 2.5, 12000000)));
            }
            return new DocumentPage(visual, PageSize, new Rect(PageSize), area);
        }
    }
}
