using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CollaViewer
{
    static partial class Tests
    {
        static byte[] Stroke(Color color, double width, params double[] xyw)
        {
            var points = Enumerable.Range(0, xyw.Length / 3).Select(i =>
                Field(2, Float(1, (float)xyw[i * 3]), Float(2, (float)xyw[i * 3 + 1]), Float(3, (float)xyw[i * 3 + 2])));
            var style = Field(3, Float(1, (float)width),
                Field(2, Float(1, color.R / 255f), Float(2, color.G / 255f), Float(3, color.B / 255f), Float(4, color.A / 255f)));
            return Field(1, points.Concat(new[] { style }).ToArray());
        }

        static string PageJson(byte[][] strokes, int? pdfPage = null)
        {
            return "{\"_dkDrawing\":[\"" + Convert.ToBase64String(strokes.SelectMany(s => s).ToArray()) + "\"],\"attachments\":[]," +
                (pdfPage == null ? "" : "\"pdfPointer\":{\"pageIndex\":" + pdfPage + ",\"pdfIndex\":0},") +
                "\"strokeCountBeforeSaving\":" + strokes.Length + "}";
        }

        static Color Pixel(BitmapSource image, double x, double y)
        {
            var pixel = new byte[4];
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(
                new Int32Rect((int)(x * image.PixelWidth), (int)(y * image.PixelHeight), 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }

        static bool Near(Color a, Color b)
        {
            return Math.Abs(a.R - b.R) < 12 && Math.Abs(a.G - b.G) < 12 && Math.Abs(a.B - b.B) < 12;
        }

        static readonly Color[] Marks = { Colors.Red, Color.FromRgb(0, 128, 0), Colors.Blue };

        // A three-page landscape PDF. Each page has a wide band in its own color across the top.
        static byte[] SamplePdf()
        {
            using (var memory = new MemoryStream())
            {
                var pdf = new PdfFile(memory);
                foreach (var color in Marks)
                {
                    var page = new NotebookPage { Paper = new Size(1485, 835) };
                    page.Ink.Add(Convert.ToBase64String(Stroke(color, 120, 200, 150, 120, 1285, 150, 120)));
                    pdf.Add(PdfFile.Prepare(page));
                }
                pdf.Finish("Sample");
                return memory.ToArray();
            }
        }

        static string PdfNote(string parent, string name, bool includePdf = true)
        {
            string note = Path.Combine(parent, name + ".cnote");
            Directory.CreateDirectory(note);
            // CollaNote leaves importedPdfDatas empty even when a PDF is attached.
            File.WriteAllText(Path.Combine(note, "basenote.cdat"), "{\"size\":[1485,835],\"importedPdfDatas\":[]}");
            // The notebook order differs from the PDF order, as after moving pages on the iPad.
            int[] order = { 2, 0, 1 };
            for (int i = 0; i < 3; i++)
                File.WriteAllText(Path.Combine(note, i + ".cpage"),
                    PageJson(new[] { Stroke(Colors.Black, 40, 300, 600, 40, 1185, 600, 40) }, order[i]));
            if (includePdf) File.WriteAllBytes(Path.Combine(note, "0.pdf"), SamplePdf());
            return note;
        }

        static void TestInk()
        {
            var page = new NotebookPage { Paper = new Size(400, 200) };
            page.Ink.Add(Convert.ToBase64String(Stroke(Colors.Black, 10, 50, 100, 4, 350, 100, 60)));
            var image = PageArt.Raster(page, 1);
            Check(Near(Pixel(image, .8, .6), Colors.Black) && Near(Pixel(image, .2, .6), Colors.White),
                "Saved point widths taper a stroke");
            page = new NotebookPage { Paper = new Size(400, 200) };
            page.Ink.Add(Convert.ToBase64String(Stroke(Color.FromArgb(128, 0, 0, 0), 10, 50, 100, 30, 200, 100, 40, 200, 100, 40, 350, 100, 60)));
            image = PageArt.Raster(page, 1);
            Check(Near(Pixel(image, .5, .5), Pixel(image, .3, .5)) && Pixel(image, .5, .5).R > 110, "Translucent ink stays even where segments overlap");
            page = new NotebookPage { Paper = new Size(400, 200) };
            page.Ink.Add(Convert.ToBase64String(Stroke(Colors.Black, 20, 50, 100, 0, 350, 100, 0)));
            Check(((GeometryDrawing)page.Ink.Lines.Children[0]).Pen.Thickness == 20, "Pen width used when points have none");
        }

        static void TestPdf(string temp)
        {
            string note = PdfNote(temp, "Slides");
            for (int i = 0; i < 3; i++)
            {
                var page = Notebook.Load(note, i);
                var image = PageArt.Raster(page, 1);
                Check(page.Warning == null && Near(Pixel(image, .5, .18), Marks[new[] { 2, 0, 1 }[i]]) && Near(Pixel(image, .5, .72), Colors.Black),
                    "Page " + (i + 1) + " shows its own PDF page under the ink");
            }
            Check(PageArt.Raster(Notebook.Load(Path.Combine(note, "1.cpage"), 0), .5).PixelWidth > 0 &&
                Notebook.Load(Path.Combine(note, "1.cpage"), 0).Pdf.Page == 0, "Single page finds the PDF beside it");

            string zip = Path.Combine(temp, "Slides.zip");
            ZipFile.CreateFromDirectory(note, zip, CompressionLevel.Fastest, true);
            Check(Near(Pixel(PageArt.Raster(Notebook.Load(zip, 1), 1), .5, .18), Colors.Red), "PDF inside a ZIP");

            string embedded = Path.Combine(temp, "Embedded.cnote");
            Directory.CreateDirectory(embedded);
            File.WriteAllText(Path.Combine(embedded, "basenote.cdat"), "{\"size\":[1485,835],\"importedPdfDatas\":[\"" + Convert.ToBase64String(SamplePdf()) + "\"]}");
            File.Copy(Path.Combine(note, "0.cpage"), Path.Combine(embedded, "0.cpage"));
            Check(Near(Pixel(PageArt.Raster(Notebook.Load(embedded, 0), 1), .5, .18), Colors.Blue), "PDF embedded in the notebook data");

            var square = new NotebookPage { Paper = new Size(1000, 1000), Pdf = Notebook.Load(note, 1).Pdf };
            var fitted = PageArt.Raster(square, .5);
            Check(Near(Pixel(fitted, .5, .32), Colors.Red) && Near(Pixel(fitted, .5, .1), Colors.White), "A PDF page keeps its proportions on other paper");

            Check(Notebook.Load(PdfNote(temp, "Waiting", false), 0).Warning.Contains("synced"), "Missing PDF explained");
            bool rejected = false;
            try { Pdf.Render(new PdfSource("bad", 0, () => new byte[] { 1, 2, 3 }), 100, 100); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Damaged PDF rejected");
            rejected = false;
            try { Pdf.Render(new PdfSource("short", 9, SamplePdf), 100, 100); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Missing PDF page rejected");
        }

        static BitmapSource Shot(FrameworkElement view)
        {
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            return bitmap;
        }

        static Viewer lastViewer;

        static Window Open(string path, Settings settings = null)
        {
            lastViewer = new Viewer(path, settings);
            var win = lastViewer.Window;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -20000;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            win.Show();
            return win;
        }

        static PaperView Paper(Window win) { return (PaperView)((Border)win.FindName("Paper")).Child; }

        static Color OnPaper(PaperView paper, int page, double x, double y)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(paper) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(x * paper.Width - 2, page * paper.Pitch + y * paper.PageHeight - 2, 4, 4) }, null, new Rect(0, 0, 4, 4));
            var bitmap = new RenderTargetBitmap(4, 4, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return Pixel(bitmap, .5, .5);
        }

        static async Task TestPdfWindow(string temp)
        {
            string note = PdfNote(temp, "Live", false);
            var win = Open(note);
            try
            {
                var paper = Paper(win);
                var warning = (Border)win.FindName("WarningBar");
                await WaitFor(() => paper.Page != null && warning.IsVisible);
                Check(Near(OnPaper(paper, 0, .5, .72), Colors.Black), "Ink stays readable while the PDF syncs");
                File.WriteAllBytes(Path.Combine(note, "0.pdf"), SamplePdf());
                await WaitFor(() => paper.Page.Pdf != null && paper.Painted && !warning.IsVisible);
                Check(Near(OnPaper(paper, 0, .5, .18), Colors.Blue), "PDF appears as soon as it arrives");
                Click(win, "Plus");
                Click(win, "Plus");
                await WaitFor(() => paper.Painted);
                Check(Near(OnPaper(paper, 0, .5, .18), Colors.Blue), "PDF redraws after zooming");
                File.WriteAllBytes(Path.Combine(note, "0.pdf"), new byte[] { 1, 2, 3 });
                await WaitFor(() => warning.IsVisible && paper.Painted);
                Check(((TextBlock)win.FindName("Warning")).Text.Contains("couldn’t be drawn"), "Damaged PDF explained without hiding the page");
            }
            finally { win.Close(); }
        }

        static string Snapshot(string folder)
        {
            return string.Join("|", Directory.GetFiles(folder).OrderBy(f => f).Select(f =>
                Path.GetFileName(f) + File.GetLastWriteTimeUtc(f).Ticks + Convert.ToBase64String(File.ReadAllBytes(f)).GetHashCode()));
        }

        static double Difference(BitmapSource a, BitmapSource b)
        {
            var first = new FormatConvertedBitmap(a, PixelFormats.Gray8, null, 0);
            var second = new FormatConvertedBitmap(new TransformedBitmap(b, new ScaleTransform((double)a.PixelWidth / b.PixelWidth,
                (double)a.PixelHeight / b.PixelHeight)), PixelFormats.Gray8, null, 0);
            int w = Math.Min(first.PixelWidth, second.PixelWidth), h = Math.Min(first.PixelHeight, second.PixelHeight);
            byte[] x = new byte[w * h], y = new byte[w * h];
            first.CopyPixels(new Int32Rect(0, 0, w, h), x, w, 0);
            second.CopyPixels(new Int32Rect(0, 0, w, h), y, w, 0);
            return x.Zip(y, (p, q) => (double)Math.Abs(p - q)).Average();
        }

        static async Task TestExport(string temp)
        {
            string note = PdfNote(temp, "Deck");
            File.WriteAllText(Path.Combine(note, "3.cpage"), PageJson(new[] {
                Stroke(Color.FromArgb(128, 200, 30, 90), 30, 100, 100, 30, 900, 700, 30),
                Stroke(Colors.Black, 10, 200, 700, 6, 1200, 200, 70), Stroke(Colors.Green, 80, 1300, 600, 80) }));
            string before = Snapshot(note), target = Path.Combine(temp, "Out.pdf");
            int reported = 0;
            string missing = Export.ToPdf(note, "Cálculo 1", target, (page, total) => reported += total == 4 ? page : 100, CancellationToken.None);
            Check(missing == null && reported == 10, "Every page exported with progress");
            for (int i = 0; i < 4; i++)
            {
                var original = PageArt.Raster(Notebook.Load(note, i), 1);
                int index = i;
                var copy = Pdf.Render(new PdfSource("export", index, () => File.ReadAllBytes(target)), 1485, 835);
                double difference = Difference(original, copy);
                Console.WriteLine("Page {0} differs by {1:0.00} of 255", i + 1, difference);
                Check(difference < 1.5, "Exported page " + (i + 1) + " matches the viewer");
            }
            string grid = Path.Combine(temp, "Grid.cnote");
            Directory.CreateDirectory(grid);
            File.WriteAllText(Path.Combine(grid, "basenote.cdat"), "{\"size\":[1050,1485],\"paperOrTemplate\":\"Gray Squarecross S\"}");
            File.WriteAllText(Path.Combine(grid, "0.cpage"), SamplePage());
            Export.ToPdf(grid, "Grid", Path.Combine(temp, "Grid.pdf"), delegate { }, CancellationToken.None);
            Check(Difference(PageArt.Raster(Notebook.Load(grid, 0), 1),
                Pdf.Render(new PdfSource("grid", 0, () => File.ReadAllBytes(Path.Combine(temp, "Grid.pdf"))), 1050, 1485)) < 1.5, "Grid paper exported");

            byte[] good = File.ReadAllBytes(target);
            var cancel = new CancellationTokenSource();
            bool stopped = false;
            try { Export.ToPdf(note, "Deck", target, (page, total) => { if (page == 2) cancel.Cancel(); }, cancel.Token); }
            catch (OperationCanceledException) { stopped = true; }
            Check(stopped && File.ReadAllBytes(target).SequenceEqual(good), "Cancelling keeps the previous file");
            File.WriteAllText(Path.Combine(note, "4.cpage"), "{");
            stopped = false;
            try { Export.ToPdf(note, "Deck", target, delegate { }, CancellationToken.None); }
            catch (InvalidDataException ex) { stopped = ex.Message.StartsWith("Page 5"); }
            Check(stopped && File.ReadAllBytes(target).SequenceEqual(good) && Directory.GetFiles(temp, "*.tmp").Length == 0,
                "An unreadable page stops the export without leaving files behind");
            File.Delete(Path.Combine(note, "4.cpage"));
            Check(Snapshot(note) == before, "Exporting never changes the notebook");

            string png = Path.Combine(temp, "Page.png");
            Export.ToPng(note, 1, png);
            var saved = BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(png)));
            Check(saved.PixelWidth == 2970 && Near(Pixel(saved, .5, .18), Colors.Red), "Page saved as a double-size image");

            var media = new Size(794, 1123);
            var printed = new NotebookPaginator(note, 1, 2, media, new Rect(20, 20, 754, 1083));
            var sheet = printed.GetPage(0);
            var bitmap = new RenderTargetBitmap(794, 1123, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(sheet.Visual);
            // Turned clockwise, the top of the page runs down the right side.
            Check(printed.PageCount == 2 && Near(Pixel(bitmap, .79, .5), Colors.Red), "Landscape page turned to fill portrait paper");

            var win = Open(note);
            try
            {
                var paper = Paper(win);
                await WaitFor(() => paper.Page != null);
                await lastViewer.SavePdf(Path.Combine(temp, "Window.pdf"));
                var text = ((TextBlock)win.FindName("ToastText")).Text;
                Check(text == "Saved Window.pdf." && ((Button)win.FindName("ToastAction")).IsVisible && File.Exists(Path.Combine(temp, "Window.pdf")),
                    "Export from the window confirms where it saved");
            }
            finally { win.Close(); }
        }

        static void TestSettings(string temp)
        {
            string file = Path.Combine(temp, "Prefs", Settings.FileName);
            var settings = Settings.Load(file);
            settings.Theme = "Dark";
            for (int i = 0; i < 310; i++) settings.Remember("note" + i, i);
            settings.Remember("note50", 7);
            settings.Save();
            settings.Save();
            var loaded = Settings.Load(file);
            Check(loaded.Theme == "Dark" && loaded.Note == "note50" && loaded.PageOf("note50") == 7 && loaded.PageOf("note2") == 0 &&
                loaded.Places.Count == 300, "Preferences and recent pages survive a restart");
            File.WriteAllText(file, "{broken");
            Check(Settings.Load(file).Places.Count == 0, "Damaged preferences fall back to defaults");
        }

        static double Luminance(Color c)
        {
            Func<byte, double> part = v => v / 255.0 <= .03928 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + .055) / 1.055, 2.4);
            return .2126 * part(c.R) + .7152 * part(c.G) + .0722 * part(c.B);
        }

        static void TestThemes()
        {
            string[] pairs = { "Body Surface", "Body Panel", "Body Hover", "Soft Surface", "Soft Panel", "Soft Subtle", "Muted Surface", "Muted Panel",
                "Muted Field", "SelectedText Selected", "Muted Selected", "WarnText WarnBack", "Blue Surface" };
            foreach (bool dark in new[] { false, true })
            {
                var win = new Window();
                Theme.Apply(win, dark);
                Func<string, double> light = key => Luminance(((SolidColorBrush)win.Resources[key]).Color) + .05;
                foreach (string pair in pairs)
                {
                    double a = light(pair.Split(' ')[0]), b = light(pair.Split(' ')[1]), ratio = Math.Max(a, b) / Math.Min(a, b);
                    if (ratio < 4.5) throw new Exception((dark ? "Dark " : "Light ") + pair + " contrast is only " + ratio.ToString("0.0"));
                }
                Check((light("Action")) * 4.5 <= 1.05, (dark ? "Dark" : "Light") + " theme text is readable");
                win.Close();
            }
        }

        static void Press(Window win, Key key)
        {
            var source = PresentationSource.FromVisual(win);
            ((UIElement)win).RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }

        static async Task TestNavigation(string temp)
        {
            string library = Path.Combine(temp, "Library");
            foreach (string name in new[] { "Week 10", "Week 2", "Week 1" }) AddNote(library, name, 400);
            string deck = PdfNote(library, "Deck");
            for (int i = 3; i < 40; i++) File.Copy(Path.Combine(deck, "0.cpage"), Path.Combine(deck, i + ".cpage"));
            var settings = Settings.Load(Path.Combine(temp, Settings.FileName));
            settings.Theme = "Light";
            var win = Open(library, settings);
            try
            {
                var notes = (ListBox)win.FindName("Notes");
                var pages = (ListBox)win.FindName("Pages");
                var paper = Paper(win);
                await WaitFor(() => notes.Items.Count == 4 && paper.Page != null);
                Click(win, "Sort");
                Check(string.Join(",", notes.Items.Cast<Note>().Select(n => n.Name)) == "Deck,Week 1,Week 2,Week 10", "Names sort in natural order");
                notes.SelectedItem = notes.Items.Cast<Note>().Single(n => n.Name == "Deck");
                await WaitFor(() => paper.Total == 40 && paper.Painted && pages.IsVisible);
                await WaitFor(() => ((Note)notes.SelectedItem).Details.Contains("40 pages"));
                Check(true, "Sidebar shows the page count");
                Func<PageThumb, BitmapSource> image = t => (BitmapSource)typeof(PageThumb).GetField("image",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(t);
                await WaitFor(() => image((PageThumb)pages.Items[1]) != null);
                Check(Near(Pixel(image((PageThumb)pages.Items[1]), .5, .18), Colors.Red), "Thumbnail shows the PDF page");
                Check(image((PageThumb)pages.Items[39]) == null, "Distant thumbnails wait until needed");
                var untouched = image((PageThumb)pages.Items[0]);
                File.WriteAllText(Path.Combine(deck, "1.cpage"), PageJson(new[] { Stroke(Colors.Lime, 200, 300, 600, 200, 1185, 600, 200) }, 0));
                await WaitFor(() => Near(Pixel(image((PageThumb)pages.Items[1]), .5, .72), Colors.Lime));
                Check(image((PageThumb)pages.Items[0]) == untouched, "A live edit redraws only its own thumbnail");
                pages.SelectedIndex = 2;
                await WaitFor(() => paper.Current == 2 && paper.Page != null);
                Check(((TextBlock)win.FindName("Number")).Text == "Page 3 of 40", "Clicking a thumbnail opens its page");
                Press(win, Key.End);
                await WaitFor(() => paper.Current == 39 && pages.SelectedIndex == 39);
                await WaitFor(() => image((PageThumb)pages.Items[39]) != null);
                Check(true, "End jumps to the last page and its thumbnail follows");
                Press(win, Key.Home);
                await WaitFor(() => paper.Current == 0);
                Click(win, "GoTo");
                var box = (TextBox)win.FindName("PageBox");
                box.Text = "25";
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(win), 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                await WaitFor(() => paper.Current == 24);
                Check(!box.IsVisible && ((Button)win.FindName("GoTo")).IsVisible, "Go to page");
                Press(win, Key.F1);
                Check(((Grid)win.FindName("Help")).IsVisible, "Shortcut list opens");
                Press(win, Key.Escape);
                Check(!((Grid)win.FindName("Help")).IsVisible, "Escape closes the shortcut list");

                ((MenuItem)win.FindName("ThemeDark")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                notes.UpdateLayout();
                var other = (ListBoxItem)notes.ItemContainerGenerator.ContainerFromIndex(2);
                Check(Luminance(((SolidColorBrush)other.Foreground).Color) > .6 && Near(OnPaper(paper, 24, .05, .5), Colors.White),
                    "Dark theme lightens text and keeps the paper white");
                foreach (string id in new[] { "Share", "TogglePages", "Reading", "Menu", "Minus", "FitWidth", "Refresh" })
                    if (string.IsNullOrEmpty(AutomationProperties.GetName((Button)win.FindName(id)))) throw new Exception(id + " has no accessible name");
                Check(true, "Icon buttons have accessible names");
                win.Width = 900;
                await WaitFor(() => !pages.IsVisible);
                var tools = (StackPanel)win.FindName("Tools");
                Check(tools.TranslatePoint(new Point(tools.ActualWidth, 0), win).X <= win.ActualWidth, "Toolbar fits a narrow window");
                win.Width = 1240;
                await WaitFor(() => pages.IsVisible);
            }
            finally { win.Close(); }

            win = Open(null, Settings.Load(Path.Combine(temp, Settings.FileName)));
            try
            {
                var paper = Paper(win);
                await WaitFor(() => paper.Page != null);
                Check(((TextBlock)win.FindName("TitleText")).Text == "Deck" && paper.Current == 24, "Reopening returns to the same note and page");
                Check((string)((Button)win.FindName("Sort")).Content == "Name" && ((MenuItem)win.FindName("ThemeDark")).IsChecked, "Sorting and theme are remembered");
            }
            finally { win.Close(); }
        }
    }
}
