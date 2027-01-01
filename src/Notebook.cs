using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using Json = System.Collections.Generic.Dictionary<string, object>;

namespace CollaViewer
{
    sealed class Note : INotifyPropertyChanged
    {
        string when;
        public event PropertyChangedEventHandler PropertyChanged;
        public string PathName { get; private set; }
        public string Folder { get; private set; }
        public string Name { get; private set; }
        public DateTime Modified { get; private set; }
        public string Details
        {
            get
            {
                int pages = NotePreview.Get(this).Pages;
                return when + (pages == 0 ? "" : "   ·   " + pages + (pages == 1 ? " page" : " pages")) +
                    (Folder.Length == 0 ? "" : "   ·   " + Path.GetFileName(Folder));
            }
        }
        public ImageSource Preview { get { return NotePreview.Get(this).Image; } }

        public void PreviewReady()
        {
            if (PropertyChanged == null) return;
            PropertyChanged(this, new PropertyChangedEventArgs("Preview"));
            PropertyChanged(this, new PropertyChangedEventArgs("Details"));
        }

        public Note(string path, string folder = "")
        {
            PathName = path;
            Folder = folder;
            Name = Path.GetFileNameWithoutExtension(path);
            // The iPad rewrites this file on every save. Folder dates can lag behind.
            string meta = Path.Combine(path, "basenote.cdat");
            Modified = File.GetLastWriteTime(File.Exists(meta) ? meta : path);
            var age = DateTime.Today - Modified.Date;
            when = age.Days == 0 ? "Today " + Modified.ToString("t") : age.Days == 1 ? "Yesterday" : Modified.ToString("d MMM yyyy");
        }

        public static bool IsPackage(string path)
        {
            return path.EndsWith(".cnote", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.Combine(path, "basenote.cdat"));
        }
    }

    sealed class NoteFolder
    {
        public string RelativePath { get; private set; }
        public string Name { get { return RelativePath == "" ? "All notes" : Path.GetFileName(RelativePath); } }
        public List<NoteFolder> Children { get; private set; }
        public int Count { get; set; }
        public bool IsExpanded { get; set; }
        public bool IsSelected { get; set; }

        public NoteFolder(string relativePath)
        {
            RelativePath = relativePath;
            Children = new List<NoteFolder>();
        }

        public bool Contains(Note note)
        {
            return RelativePath == "" || note.Folder == RelativePath ||
                note.Folder.StartsWith(RelativePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }

    sealed class NoteLibrary
    {
        public readonly List<Note> Notes = new List<Note>();
        public readonly List<NoteFolder> Roots = new List<NoteFolder>();
        public readonly Dictionary<string, NoteFolder> Folders =
            new Dictionary<string, NoteFolder>(StringComparer.OrdinalIgnoreCase);

        public NoteLibrary()
        {
            var all = new NoteFolder("");
            Roots.Add(all);
            Folders.Add("", all);
        }

        public static NoteLibrary Discover(string root)
        {
            var library = new NoteLibrary();
            if (File.Exists(root) || Note.IsPackage(root))
                library.Notes.Add(new Note(root));
            else
                library.Scan(root, "", library.Roots, 0);
            library.Roots[0].Count = library.Notes.Count;
            library.Notes.Sort((a, b) => a.Modified == b.Modified
                ? StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name) : b.Modified.CompareTo(a.Modified));
            return library;
        }

        public bool SameFolders(NoteLibrary other)
        {
            return Folders.Count == other.Folders.Count && Folders.Values.All(folder =>
            {
                NoteFolder existing;
                return other.Folders.TryGetValue(folder.RelativePath, out existing) &&
                    existing.RelativePath == folder.RelativePath && existing.Count == folder.Count;
            });
        }

        public bool SameNotes(NoteLibrary other)
        {
            return Notes.Count == other.Notes.Count && Notes.Zip(other.Notes,
                    (a, b) => a.PathName == b.PathName && a.Modified == b.Modified).All(equal => equal);
        }

        void Scan(string dir, string folder, List<NoteFolder> children, int depth)
        {
            if (depth > 20) return;
            foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos()
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (item.Extension.Equals(".cnote", StringComparison.OrdinalIgnoreCase))
                    Notes.Add(new Note(item.FullName, folder));
                else if (item is DirectoryInfo)
                {
                    var child = new NoteFolder(Path.Combine(folder, item.Name));
                    children.Add(child);
                    Folders.Add(child.RelativePath, child);
                    int start = Notes.Count;
                    try { Scan(item.FullName, child.RelativePath, child.Children, depth + 1); }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
                    child.Count = Notes.Count - start;
                }
            }
        }
    }

    sealed class NotebookPage
    {
        public Size Paper = new Size(1050, 1485);
        public int Index;
        public int Total;
        public string SourceName;
        public string Template;
        public PdfSource Pdf;
        public Ink Ink = new Ink();
        public string Warning;
        public string Error;
    }

    // Only read the requested page. ZIP entries are streamed in place, never extracted.
    static class Notebook
    {
        const int Limit = 64 * 1024 * 1024;
        const int PdfLimit = 256 * 1024 * 1024;

        static byte[] Bytes(Stream stream, int limit)
        {
            using (stream)
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[81920];
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > limit)
                        throw new InvalidDataException("A note component exceeds " + limit / 1048576 + " MB.");
                    buffer.Write(chunk, 0, read);
                }
                return buffer.ToArray();
            }
        }

        static Json Parse(Stream stream)
        {
            var text = Encoding.UTF8.GetString(Bytes(stream, Limit)).TrimStart('\ufeff');
            var json = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 64 };
            var result = json.DeserializeObject(text) as Json;
            if (result == null) throw new InvalidDataException("Unrecognized page data.");
            return result;
        }

        static object[] ArrayValue(Json json, string key)
        {
            object obj;
            return json.TryGetValue(key, out obj) && obj is object[] ? (object[])obj : new object[0];
        }

        static int PageNo(string path)
        {
            int number;
            return int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None,
                CultureInfo.InvariantCulture, out number) ? number : int.MaxValue;
        }

        static FileStream Open(string path)
        {
            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        public static NotebookPage Load(string path, int index)
        {
            if (Directory.Exists(path))
                return Read(Directory.GetFiles(path), Open, index);
            if (path.EndsWith(".cpage", StringComparison.OrdinalIgnoreCase))
            {
                var meta = Path.Combine(Path.GetDirectoryName(path), "basenote.cdat");
                var siblings = Directory.GetFiles(Path.GetDirectoryName(path), "*.pdf");
                return Read((File.Exists(meta) ? new[] { path, meta } : new[] { path }).Concat(siblings), Open, 0);
            }
            using (var stream = Open(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var files = zip.Entries.Where(e => !e.FullName.StartsWith("__MACOSX/") &&
                    !e.Name.StartsWith(".")).Select(e => e.FullName).ToList();
                var meta = files.FirstOrDefault(x => IsMeta(x));
                if (meta != null)
                    files.RemoveAll(x => Path.GetDirectoryName(x) != Path.GetDirectoryName(meta));
                var result = Read(files, x => zip.GetEntry(x).Open(), index, Stamp(path) + "|");
                if (result.Pdf != null)
                {
                    // The archive closes after this read, so reopen it if the PDF is needed.
                    string entry = result.Pdf.Key.Substring(result.Pdf.Key.LastIndexOf('|') + 1);
                    result.Pdf = new PdfSource(result.Pdf.Key, result.Pdf.Page, () => {
                        using (var again = Open(path))
                        using (var archive = new ZipArchive(again, ZipArchiveMode.Read))
                            return Bytes(archive.GetEntry(entry).Open(), PdfLimit);
                    });
                }
                return result;
            }
        }

        static bool IsMeta(string path)
        {
            return Path.GetFileName(path).Equals("basenote.cdat", StringComparison.OrdinalIgnoreCase);
        }

        static string Stamp(string path)
        {
            var info = new FileInfo(path);
            return path + ":" + info.Length + ":" + info.LastWriteTimeUtc.Ticks;
        }

        // Pages created from a PDF name the file by index. Older notes may embed it instead.
        static PdfSource FindPdf(IEnumerable<string> files, Func<string, Stream> open, Json meta, Json page, string archive)
        {
            object value, number;
            if (!page.TryGetValue("pdfPointer", out value) || !(value is Json)) return null;
            var pointer = (Json)value;
            int index = pointer.TryGetValue("pdfIndex", out number) ? Convert.ToInt32(number) : 0;
            int pageIndex = pointer.TryGetValue("pageIndex", out number) ? Convert.ToInt32(number) : 0;
            string path = files.FirstOrDefault(x => x.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && PageNo(x) == index);
            if (path != null)
                return new PdfSource(archive == null ? Stamp(path) : archive + path, pageIndex, () => Bytes(open(path), PdfLimit));
            var embedded = ArrayValue(meta, "importedPdfDatas");
            string data = index >= 0 && index < embedded.Length ? embedded[index] as string : null;
            if (data != null && data.StartsWith("JVBERi"))
                return new PdfSource("embedded:" + data.Length + ":" + data.GetHashCode(), pageIndex, () => Convert.FromBase64String(data));
            throw new FileNotFoundException();
        }

        // The notebook's own small cover image, shown in the sidebar.
        public static byte[] Cover(string path)
        {
            object image;
            return Parse(Open(Path.Combine(path, "basenote.cdat"))).TryGetValue("thumbnail", out image) && image is string
                ? Convert.FromBase64String((string)image) : null;
        }

        static NotebookPage Read(IEnumerable<string> files, Func<string, Stream> open, int requested, string archive = null)
        {
            var result = new NotebookPage();
            var metaPath = files.FirstOrDefault(IsMeta);
            var meta = metaPath == null ? new Json() : Parse(open(metaPath));
            object template;
            if (meta.TryGetValue("paperOrTemplate", out template)) result.Template = template as string;
            var dimensions = ArrayValue(meta, "size");
            if (dimensions.Length >= 2)
            {
                double w = Convert.ToDouble(dimensions[0]), h = Convert.ToDouble(dimensions[1]);
                if (w >= 1 && h >= 1 && w <= 100000 && h <= 100000)
                    result.Paper = new Size(w, h);
            }

            var pages = files.Where(x => x.EndsWith(".cpage", StringComparison.OrdinalIgnoreCase))
                .OrderBy(PageNo).ThenBy(x => x).ToList();
            var inline = ArrayValue(meta, "pages");
            result.Total = pages.Count > 0 ? pages.Count : inline.Length;
            if (result.Total == 0) throw new InvalidDataException("No pages found. Check that the note has finished syncing.");
            result.Index = Math.Max(0, Math.Min(requested, result.Total - 1));
            if (pages.Count > 0) result.SourceName = pages[result.Index];
            // Preserve the index and navigation even if one page is incomplete during sync.
            try
            {
                var page = pages.Count > 0 ? Parse(open(pages[result.Index])) : inline[result.Index] as Json;
                ReadPage(result, meta, page);
                try { result.Pdf = FindPdf(files, open, meta, page, archive); }
                catch (FileNotFoundException)
                {
                    result.Warning = "The PDF behind this page hasn’t synced to this PC yet." +
                        (result.Warning == null ? "" : " " + result.Warning);
                }
            }
            catch (Exception ex)
            {
                result.Error = ex is IOException || ex is InvalidDataException ? ex.Message :
                    "This page is incomplete or uses an unsupported drawing format.";
            }
            return result;
        }

        static void ReadPage(NotebookPage result, Json meta, Json page)
        {
            if (page == null) throw new InvalidDataException("Unsupported page format.");

            var blocks = ArrayValue(page, "_dkDrawing");
            foreach (var block in blocks)
            {
                if (!(block is string)) throw new InvalidDataException("Unsupported drawing format.");
                result.Ink.Add((string)block);
            }
            result.Ink.Lines.Freeze();
            var warnings = new List<string>();
            if (ArrayValue(page, "attachments").Length > 0) warnings.Add("attachments");
            object count;
            if (page.TryGetValue("strokeCountBeforeSaving", out count) && Convert.ToInt32(count) > result.Ink.Count)
                warnings.Add("some strokes");
            else if (result.Ink.Count == 0 && !page.ContainsKey("strokeCountBeforeSaving"))
                warnings.Add("unrecognized drawing data");
            if (warnings.Count > 0) result.Warning = "Not shown: " + string.Join(", ", warnings) + ".";
        }
    }
}
