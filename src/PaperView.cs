using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace CollaViewer
{
    // One scroll extent, with just the visible sheets and their neighbors in memory.
    sealed class PaperView : FrameworkElement
    {
        public const double Gap = 18;
        readonly Dictionary<int, NotebookPage> pages = new Dictionary<int, NotebookPage>();
        readonly HashSet<int> stale = new HashSet<int>();
        readonly HashSet<int> failed = new HashSet<int>();
        static readonly Pen GridPen = new Pen(new SolidColorBrush(Color.FromRgb(211, 215, 220)), 1);
        StreamGeometry crosses;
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
            if (Paper != page.Paper) crosses = null;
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
            if (page.Error != null) failed.Add(page.Index);
            if (page.Error != null && previous != null && previous.Error == null &&
                previous.SourceName == page.SourceName && previous.Total == page.Total)
                return;
            pages[page.Index] = page;
        }

        public void Resize(double scale)
        {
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
            int start = Math.Max(0, IndexAt(top) - 1);
            int end = Math.Min(Total - 1, IndexAt(top + height) + 1);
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
            if (Current != center)
            {
                Current = center;
                Changed();
            }
            if (!fetching) Fetch();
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
            }
            fetching = false;
        }

        // The small square-cross template has 29 columns on a 1050-unit sheet.
        // Keep its spacing fixed in paper coordinates as the user zooms.
        Geometry CrossGrid()
        {
            if (crosses != null) return crosses;
            const double pitch = 34.45;
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                for (double y = Paper.Height / 2 % pitch + pitch; y < Paper.Height - pitch; y += pitch)
                for (double x = Paper.Width / 2 % pitch + pitch; x < Paper.Width - pitch; x += pitch)
                {
                    ctx.BeginFigure(new Point(x - 4, y), false, false);
                    ctx.LineTo(new Point(x + 4, y), true, false);
                    ctx.BeginFigure(new Point(x, y - 4), false, false);
                    ctx.LineTo(new Point(x, y + 4), true, false);
                }
            }
            geometry.Freeze();
            return crosses = geometry;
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
                    if (page.Template == "Gray Squarecross S" && Paper.Width * Paper.Height <= 20000000)
                        dc.DrawGeometry(null, GridPen, CrossGrid());
                    dc.DrawDrawing(page.Ink.Lines);
                    dc.Pop();
                }
                dc.Pop();
            }
        }
    }
}
