using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CollaViewer
{
    // Draws one sheet in paper coordinates for the screen, thumbnails, images and print.
    static class PageArt
    {
        public static readonly Pen GridPen = MakeGridPen();
        static Tuple<Size, Geometry> crosses;

        static Pen MakeGridPen()
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(211, 215, 220)), 1);
            pen.Freeze();
            return pen;
        }

        // The small square-cross template has 29 columns on a 1050-unit sheet.
        // Keep its spacing fixed in paper coordinates as the user zooms.
        public static Geometry Grid(NotebookPage page)
        {
            var paper = page.Paper;
            if (page.Template != "Gray Squarecross S" || page.Pdf != null || paper.Width * paper.Height > 20000000) return null;
            var known = crosses;
            if (known != null && known.Item1 == paper) return known.Item2;
            const double pitch = 34.45;
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                for (double y = paper.Height / 2 % pitch + pitch; y < paper.Height - pitch; y += pitch)
                for (double x = paper.Width / 2 % pitch + pitch; x < paper.Width - pitch; x += pitch)
                {
                    ctx.BeginFigure(new Point(x - 4, y), false, false);
                    ctx.LineTo(new Point(x + 4, y), true, false);
                    ctx.BeginFigure(new Point(x, y - 4), false, false);
                    ctx.LineTo(new Point(x, y + 4), true, false);
                }
            }
            geometry.Freeze();
            crosses = Tuple.Create(paper, (Geometry)geometry);
            return geometry;
        }

        public static Rect Fit(BitmapSource sheet, Size paper)
        {
            double scale = Math.Min(paper.Width / sheet.PixelWidth, paper.Height / sheet.PixelHeight);
            double w = sheet.PixelWidth * scale, h = sheet.PixelHeight * scale;
            return new Rect((paper.Width - w) / 2, (paper.Height - h) / 2, w, h);
        }

        public static void Draw(DrawingContext dc, NotebookPage page, BitmapSource sheet)
        {
            var paper = new Rect(page.Paper);
            dc.DrawRectangle(Brushes.White, null, paper);
            dc.PushClip(new RectangleGeometry(paper));
            var grid = Grid(page);
            if (grid != null) dc.DrawGeometry(null, GridPen, grid);
            if (sheet != null) dc.DrawImage(sheet, Fit(sheet, page.Paper));
            dc.DrawDrawing(page.Ink.Lines);
            dc.Pop();
        }

        // Keeps huge sheets within a sensible bitmap size.
        public static double Limit(Size paper, double scale, double pixels)
        {
            double area = paper.Width * paper.Height * scale * scale;
            return area > pixels ? scale * Math.Sqrt(pixels / area) : scale;
        }

        public static BitmapSource Sheet(NotebookPage page, double scale)
        {
            return page.Pdf == null ? null : Pdf.Render(page.Pdf, page.Paper.Width * scale, page.Paper.Height * scale);
        }

        public static BitmapSource Raster(NotebookPage page, double scale)
        {
            scale = Limit(page.Paper, scale, 24000000);
            var sheet = Sheet(page, scale);
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var dc = visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                Draw(dc, page, sheet);
            }
            var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(page.Paper.Width * scale)),
                Math.Max(1, (int)Math.Round(page.Paper.Height * scale)), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
    }

    // WPF ties bitmap rendering to a thread with a dispatcher. One background thread
    // keeps thumbnails and exports from freezing the window.
    static class Studio
    {
        static readonly Lazy<Dispatcher> worker = new Lazy<Dispatcher>(Start);

        static Dispatcher Start()
        {
            Dispatcher result = null;
            using (var ready = new ManualResetEvent(false))
            {
                var thread = new Thread(() => {
                    result = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }) { IsBackground = true, Name = "Page renderer" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.WaitOne();
            }
            return result;
        }

        public static Task<T> Run<T>(Func<T> work)
        {
            return worker.Value.InvokeAsync(work).Task;
        }
    }
}
