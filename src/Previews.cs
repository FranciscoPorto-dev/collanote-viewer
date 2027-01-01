using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CollaViewer
{
    // Cover images and page counts for the sidebar, kept across library refreshes.
    sealed class NotePreview
    {
        static readonly Dictionary<string, NotePreview> known = new Dictionary<string, NotePreview>();
        static readonly SemaphoreSlim turns = new SemaphoreSlim(2);
        DateTime stamp;
        public ImageSource Image { get; private set; }
        public int Pages { get; private set; }

        // Call from the window's thread. An older image stays visible while a new one loads.
        public static NotePreview Get(Note note)
        {
            NotePreview preview;
            if (!known.TryGetValue(note.PathName, out preview)) known[note.PathName] = preview = new NotePreview();
            if (preview.stamp != note.Modified)
            {
                preview.stamp = note.Modified;
                preview.Load(note);
            }
            return preview;
        }

        async void Load(Note note)
        {
            await turns.WaitAsync();
            try
            {
                var loaded = await Task.Run(() => Read(note.PathName));
                if (stamp != note.Modified) return;
                Image = loaded.Item1 ?? Image;
                Pages = loaded.Item2;
                note.PreviewReady();
            }
            catch (Exception) { }
            finally { turns.Release(); }
        }

        static Tuple<BitmapSource, int> Read(string path)
        {
            if (!Directory.Exists(path)) return Tuple.Create((BitmapSource)null, 0);
            int pages = Directory.EnumerateFiles(path, "*.cpage").Count();
            BitmapSource image = null;
            try
            {
                // Reading an online-only file would make iCloud download it.
                const FileAttributes remote = FileAttributes.Offline | (FileAttributes)0x440000;
                var bytes = (File.GetAttributes(Path.Combine(path, "basenote.cdat")) & remote) != 0 ? null : Notebook.Cover(path);
                if (bytes != null)
                {
                    var cover = new BitmapImage();
                    cover.BeginInit();
                    cover.CacheOption = BitmapCacheOption.OnLoad;
                    cover.DecodePixelHeight = 120;
                    cover.StreamSource = new MemoryStream(bytes);
                    cover.EndInit();
                    cover.Freeze();
                    image = cover;
                }
            }
            catch (Exception) { }
            return Tuple.Create(image, pages);
        }
    }

    sealed class PageThumb : INotifyPropertyChanged
    {
        readonly Action<PageThumb> request;
        ImageSource image;
        public bool Stale = true;
        public event PropertyChangedEventHandler PropertyChanged;
        public int Index { get; private set; }
        public string Label { get { return (Index + 1).ToString(); } }
        public string Name { get { return "Page " + Label; } }
        public double Width { get; private set; }
        public double Height { get; private set; }

        public PageThumb(int index, Size size, Action<PageThumb> onRequest)
        {
            Index = index;
            Width = size.Width;
            Height = size.Height;
            request = onRequest;
        }

        // The list only asks for images it is about to show.
        public ImageSource Image
        {
            get
            {
                if (Stale) request(this);
                return image;
            }
            set
            {
                image = value;
                Stale = false;
                Notify();
            }
        }

        public void Notify()
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Image"));
        }
    }

    // The page column. Draws the most recently requested thumbnails first, so a fast
    // scroll through a long notebook doesn't wait for the pages it skipped.
    sealed class PageStrip
    {
        readonly ListBox list;
        readonly List<PageThumb> pending = new List<PageThumb>();
        List<PageThumb> items = new List<PageThumb>();
        string[] stamps;
        string source;
        Size paper;
        bool working;
        public bool Selecting { get; private set; }

        public PageStrip(ListBox list) { this.list = list; }

        public void Clear()
        {
            source = null;
            items = new List<PageThumb>();
            pending.Clear();
            list.ItemsSource = null;
        }

        // One entry per page, from the metadata the monitor already collected.
        static string[] Stamps(NotebookPage page, string version)
        {
            var files = (version ?? "").Split('|');
            string shared = page.Template + string.Concat(files.Where(f => f.IndexOf(".pdf:", StringComparison.OrdinalIgnoreCase) > 0));
            var stamps = files.Where(f => f.IndexOf(".cpage:", StringComparison.OrdinalIgnoreCase) > 0)
                .OrderBy(f => { int n; return int.TryParse(f.Substring(0, f.IndexOf('.')), out n) ? n : int.MaxValue; })
                .ThenBy(f => f).Select(f => shared + f).ToArray();
            return stamps.Length == page.Total ? stamps : Enumerable.Repeat(version, page.Total).ToArray();
        }

        public void Show(string path, NotebookPage page, string version)
        {
            var latest = Stamps(page, version);
            if (source == path && items.Count == page.Total && paper == page.Paper)
            {
                // While someone writes on the iPad, only redraw the page that changed.
                for (int i = 0; i < items.Count; i++)
                {
                    if (latest[i] == stamps[i]) continue;
                    items[i].Stale = true;
                    items[i].Notify();
                }
                stamps = latest;
                return;
            }
            stamps = latest;
            source = path;
            paper = page.Paper;
            double scale = Math.Min(116 / paper.Width, 150 / paper.Height);
            var size = new Size(Math.Max(8, paper.Width * scale), Math.Max(8, paper.Height * scale));
            pending.Clear();
            items = Enumerable.Range(0, page.Total).Select(i => new PageThumb(i, size, Request)).ToList();
            Selecting = true;
            list.ItemsSource = items;
            Selecting = false;
        }

        public void Select(int index)
        {
            if (index < 0 || index >= items.Count || list.SelectedIndex == index) return;
            Selecting = true;
            list.SelectedIndex = index;
            list.ScrollIntoView(items[index]);
            Selecting = false;
        }

        void Request(PageThumb thumb)
        {
            pending.Remove(thumb);
            pending.Add(thumb);
            if (!working) Work();
        }

        async void Work()
        {
            working = true;
            await Task.Yield();
            while (pending.Count > 0)
            {
                var thumb = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                string path = source;
                double scale = thumb.Width / paper.Width * 2;
                ImageSource image = null;
                try
                {
                    image = await Studio.Run(() => {
                        var page = Notebook.Load(path, thumb.Index);
                        return page.Error == null ? PageArt.Raster(page, scale) : null;
                    });
                }
                catch (Exception) { }
                if (!items.Contains(thumb)) continue;
                // Keep the last good image while a page is mid-sync.
                if (image != null) thumb.Image = image;
                else thumb.Stale = false;
            }
            working = false;
        }
    }
}
