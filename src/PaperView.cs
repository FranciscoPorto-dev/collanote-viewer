using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CollaViewer
{
    // One scroll extent, with just the visible sheets and their neighbors in memory.
    sealed class PaperView : FrameworkElement
    {
        public const double Gap = 18;
        readonly Dictionary<int, NotebookPage> pages = new Dictionary<int, NotebookPage>();
        readonly HashSet<int> stale = new HashSet<int>();
        readonly HashSet<int> failed = new HashSet<int>();
        readonly Dictionary<int, Sheet> sheets = new Dictionary<int, Sheet>();
        readonly DispatcherTimer settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        int shownFirst, shownLast;
        bool painting;
        string path;
        int first, last, generation;
        bool fetching;
        public event Action Changed;
        public Size Paper { get; private set; }
        public int Total { get; private set; }
        public int Current { get; private set; }
        public double Scale { get; private set; }
        public double PageHeight { get { return Paper.Height * Scale; } }
        public double Pitch { get { return PageHeight + Gap; } }
        public NotebookPage Page { get { return At(Current); } }
        public bool NeedsRetry { get { return failed.Count > 0; } }

        sealed class Sheet
        {
            public PdfSource Source;
            public int Width;
            public BitmapSource Image;
        }

        public PaperView()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            settle.Tick += delegate { settle.Stop(); Paint(); };
        }

        public NotebookPage At(int index)
        {
            NotebookPage page;
            return pages.TryGetValue(index, out page) ? page : null;
        }

        public void Clear()
        {
            ++generation;
            pages.Clear();
            stale.Clear();
            failed.Clear();
            sheets.Clear();
            settle.Stop();
            Total = Current = 0;
            fetching = false;
            InvalidateVisual();
        }

        public void SetDocument(string source, NotebookPage page)
        {
            ++generation;
            fetching = false;
            path = source;
            if (Total == 0) Current = page.Index;
            Total = page.Total;
            Current = Math.Min(Current, Total - 1);
            Paper = page.Paper;
            stale.Clear();
            failed.Clear();
            stale.UnionWith(pages.Keys);
            Store(page);
            InvalidateVisual();
        }

        void Store(NotebookPage page)
        {
            var previous = At(page.Index);
            stale.Remove(page.Index);
            Sheet sheet;
            if (sheets.TryGetValue(page.Index, out sheet) && sheet.Image == null) sheets.Remove(page.Index);
            if (page.Error != null) failed.Add(page.Index);
            if (page.Error != null && previous != null && previous.Error == null &&
                previous.SourceName == page.SourceName && previous.Total == page.Total)
                return;
            pages[page.Index] = page;
        }

        public void Resize(double scale)
        {
            if (Scale != scale && sheets.Count > 0) { settle.Stop(); settle.Start(); }
            Scale = scale;
            Width = Paper.Width * scale;
            Height = Total * Pitch - Gap;
            InvalidateVisual();
        }

        public int IndexAt(double y)
        {
            return Math.Max(0, Math.Min(Total - 1, (int)Math.Floor((y + Gap / 2) / Pitch)));
        }

        public void UpdateRange(double top, double height)
        {
            if (Total == 0 || Scale <= 0) return;
            int center = IndexAt(top + height / 2);
            if (top <= 0) center = 0;
            else if (top + height >= Height) center = Total - 1;
            shownFirst = IndexAt(top);
            shownLast = IndexAt(top + height);
            int start = Math.Max(0, shownFirst - 1);
            int end = Math.Min(Total - 1, shownLast + 1);
            if (start != first || end != last) InvalidateVisual();
            first = start;
            last = end;
            foreach (int i in pages.Keys.Where(i => i < first || i > last).ToList())
            {
                pages.Remove(i);
                stale.Remove(i);
                failed.Remove(i);
                InvalidateVisual();
            }
            foreach (int i in sheets.Keys.Where(i => i < first || i > last).ToList()) sheets.Remove(i);
            if (Current != center)
            {
                Current = center;
                Changed();
            }
            if (!fetching) Fetch();
            Paint();
        }

        // Re-evaluate the range after each load so a scrollbar jump can't queue
        // downloads for every intervening iCloud page.
        async void Fetch()
        {
            int id = generation;
            string source = path;
            fetching = true;
            while (true)
            {
                int next = -1;
                for (int i = first; i <= last; i++)
                {
                    if (pages.ContainsKey(i) && !stale.Contains(i)) continue;
                    if (next < 0 || Math.Abs(i - Current) < Math.Abs(next - Current)) next = i;
                }
                if (next < 0) break;
                NotebookPage page;
                try { page = await Task.Run(() => Notebook.Load(source, next)); }
                catch (Exception ex) { page = new NotebookPage { Index = next, Error = ex.Message }; }
                if (id != generation) return;
                if (next < first || next > last) continue;
                if (page.Index != next || page.Total != Total)
                    page = new NotebookPage { Index = next, Error = "Waiting for the notebook to finish syncing." };
                Store(page);
                InvalidateVisual();
                Changed();
                Paint();
            }
            fetching = false;
        }

        double Dpi { get { return VisualTreeHelper.GetDpi(this).PixelsPerDip; } }

        // Render PDF pages at screen resolution once zooming settles. Neighbors stay
        // small in memory until they scroll into view.
        int WantedWidth(int index)
        {
            bool visible = index >= shownFirst && index <= shownLast;
            return (int)Math.Ceiling(Paper.Width * PageArt.Limit(Paper, Scale * Dpi, visible ? 16000000 : 2000000));
        }

        bool NeedsSheet(int index)
        {
            var page = At(index);
            if (page == null || page.Pdf == null || page.Error != null) return false;
            Sheet sheet;
            if (!sheets.TryGetValue(index, out sheet) || !sheet.Source.Same(page.Pdf)) return true;
            int wanted = WantedWidth(index);
            return sheet.Image != null && (wanted > sheet.Width * 1.02 || wanted < sheet.Width * .4);
        }

        async void Paint()
        {
            if (painting || settle.IsEnabled) return;
            int id = generation;
            painting = true;
            while (!settle.IsEnabled)
            {
                int next = -1;
                for (int i = first; i <= last; i++)
                    if (NeedsSheet(i) && (next < 0 || Math.Abs(i - Current) < Math.Abs(next - Current))) next = i;
                if (next < 0) break;
                var page = At(next);
                var sheet = new Sheet { Source = page.Pdf, Width = WantedWidth(next) };
                string problem = null;
                try { sheet.Image = await Task.Run(() => PageArt.Sheet(page, sheet.Width / page.Paper.Width)); }
                catch (Exception ex) { problem = "The PDF behind this page couldn’t be drawn. " + ex.Message; }
                if (id != generation)
                {
                    // Another document took over. Its own pass starts below.
                    id = generation;
                    continue;
                }
                if (next < first || next > last || At(next) == null || !sheet.Source.Same(At(next).Pdf)) continue;
                sheets[next] = sheet;
                if (problem != null) At(next).Warning = problem;
                InvalidateVisual();
                if (problem != null) Changed();
            }
            painting = false;
        }

        // True once every visible page shows its PDF background.
        public bool Painted
        {
            get { return !painting && !settle.IsEnabled && !Enumerable.Range(first, Math.Max(0, last - first + 1)).Any(NeedsSheet); }
        }

        protected override void OnDpiChanged(DpiScale before, DpiScale after)
        {
            base.OnDpiChanged(before, after);
            InvalidateVisual();
            Paint();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Total == 0 || Scale <= 0) return;
            for (int i = first; i <= last && i < Total; i++)
            {
                var rect = new Rect(0, i * Pitch, Width, PageHeight);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(18, 30, 45, 70)), null,
                    new Rect(-2, rect.Y - 1, Width + 4, PageHeight + 4));
                dc.DrawRectangle(Brushes.White, null, rect);
                dc.PushClip(new RectangleGeometry(rect));
                var page = At(i);
                if (page == null || page.Error != null)
                {
                    var text = new FormattedText(page == null ? "Loading page…" : "Couldn’t load page " + (i + 1),
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, Brushes.SlateGray, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    dc.DrawText(text, new Point((Width - text.Width) / 2, rect.Y + (PageHeight - text.Height) / 2));
                }
                else
                {
                    dc.PushTransform(new MatrixTransform(Scale, 0, 0, Scale, 0, rect.Y));
                    Sheet sheet;
                    PageArt.Draw(dc, page, sheets.TryGetValue(i, out sheet) ? sheet.Image : null);
                    dc.Pop();
                }
                dc.Pop();
            }
        }
    }
}
