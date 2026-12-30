using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using Json = System.Collections.Generic.Dictionary<string, object>;

namespace CollaViewer
{
    sealed class Note
    {
        public string PathName { get; private set; }
        public string Name { get; private set; }
        public DateTime Modified { get; private set; }
        public string Details { get; private set; }

        public Note(string path, string folder = "")
        {
            PathName = path;
            Name = Path.GetFileNameWithoutExtension(path);
            Modified = File.GetLastWriteTime(path);
            Details = (folder.Length == 0 ? "" : folder + "   ·   ") + Modified.ToString("d MMM yyyy");
        }

        public static bool IsPackage(string path)
        {
            return path.EndsWith(".cnote", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.Combine(path, "basenote.cdat"));
        }

        public static List<Note> Discover(string root)
        {
            var results = new List<Note>();
            if (File.Exists(root) || IsPackage(root))
                results.Add(new Note(root));
            else
                Scan(root, "", results, 0);
            return results.OrderByDescending(n => n.Modified).ThenBy(n => n.Name).ToList();
        }

        static void Scan(string dir, string folder, List<Note> notes, int depth)
        {
            if (depth > 20) return;
            foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (item.Extension.Equals(".cnote", StringComparison.OrdinalIgnoreCase))
                    notes.Add(new Note(item.FullName, folder));
                else if (item is DirectoryInfo)
                {
                    try { Scan(item.FullName, Path.Combine(folder, item.Name), notes, depth + 1); }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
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
        public Ink Ink = new Ink();
        public string Warning;
        public string Error;
    }

    // Only read the requested page. ZIP entries are streamed in place, never extracted.
    static class Notebook
    {
        const int Limit = 64 * 1024 * 1024;

        static Json Parse(Stream stream)
        {
            using (stream)
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[81920];
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > Limit) throw new InvalidDataException("A note component exceeds 64 MB.");
                    buffer.Write(chunk, 0, read);
                }
                var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('\ufeff');
                var json = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 64 };
                var result = json.DeserializeObject(text) as Json;
                if (result == null) throw new InvalidDataException("Unrecognized page data.");
                return result;
            }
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
                return Read(File.Exists(meta) ? new[] { path, meta } : new[] { path }, Open, 0);
            }
            using (var stream = Open(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var files = zip.Entries.Where(e => !e.FullName.StartsWith("__MACOSX/") &&
                    !e.Name.StartsWith(".")).Select(e => e.FullName).ToList();
                var meta = files.FirstOrDefault(x => IsMeta(x));
                if (meta != null)
                    files.RemoveAll(x => Path.GetDirectoryName(x) != Path.GetDirectoryName(meta));
                return Read(files, x => zip.GetEntry(x).Open(), index);
            }
        }

        static bool IsMeta(string path)
        {
            return Path.GetFileName(path).Equals("basenote.cdat", StringComparison.OrdinalIgnoreCase);
        }

        static NotebookPage Read(IEnumerable<string> files, Func<string, Stream> open, int requested)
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
            if (ArrayValue(meta, "importedPdfDatas").Length > 0) warnings.Add("PDF backgrounds");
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
