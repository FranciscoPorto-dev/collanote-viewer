using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace CollaViewer
{
    // A page of the PDF a notebook was created from. The key changes with the file.
    sealed class PdfSource
    {
        public readonly string Key;
        public readonly int Page;
        public readonly Func<byte[]> Read;

        public PdfSource(string key, int page, Func<byte[]> read)
        {
            Key = key;
            Page = page;
            Read = read;
        }

        public bool Same(PdfSource other) { return other != null && other.Key == Key && other.Page == Page; }
    }

    // Uses the PDF renderer built into Windows 10 and later. Call from background threads.
    static class Pdf
    {
        sealed class Open
        {
            public string Key;
            public object Document;
        }

        static readonly List<Open> cache = new List<Open>();

        // Fits the page inside the given pixel box, keeping its proportions.
        public static BitmapSource Render(PdfSource source, double width, double height)
        {
            try
            {
                lock (cache) return Draw(source, width, height);
            }
            catch (OutOfMemoryException) { throw; }
            catch (TypeLoadException) { throw new InvalidDataException("PDF pages need Windows 10 or later."); }
            catch (FileNotFoundException) { throw new InvalidDataException("PDF pages need Windows 10 or later."); }
            catch (InvalidDataException) { throw; }
            catch (IOException) { throw; }
            catch (Exception) { throw new InvalidDataException("Windows couldn’t read this PDF."); }
        }

        public static void Forget() { lock (cache) cache.Clear(); }

        static void Wait(IAsyncInfo work)
        {
            while (work.Status == AsyncStatus.Started) Thread.Sleep(1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static PdfDocument Load(PdfSource source)
        {
            var known = cache.FirstOrDefault(x => x.Key == source.Key);
            if (known == null)
            {
                var stream = new InMemoryRandomAccessStream();
                var writer = new DataWriter(stream);
                writer.WriteBytes(source.Read());
                var store = writer.StoreAsync();
                Wait(store);
                store.GetResults();
                writer.DetachStream();
                stream.Seek(0);
                var load = PdfDocument.LoadFromStreamAsync(stream);
                Wait(load);
                known = new Open { Key = source.Key, Document = load.GetResults() };
                if (cache.Count > 1) cache.RemoveAt(0);
            }
            else cache.Remove(known);
            cache.Add(known);
            return (PdfDocument)known.Document;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static BitmapSource Draw(PdfSource source, double width, double height)
        {
            var document = Load(source);
            if (source.Page < 0 || source.Page >= document.PageCount)
                throw new InvalidDataException("The PDF doesn’t contain this page.");
            using (var page = document.GetPage((uint)source.Page))
            using (var output = new InMemoryRandomAccessStream())
            {
                double scale = Math.Min(width / page.Size.Width, height / page.Size.Height);
                var options = new PdfPageRenderOptions {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale))
                };
                var render = page.RenderToStreamAsync(output, options);
                Wait(render);
                render.GetResults();
                using (var reader = new DataReader(output.GetInputStreamAt(0)))
                {
                    var load = reader.LoadAsync((uint)output.Size);
                    Wait(load);
                    var bytes = new byte[load.GetResults()];
                    reader.ReadBytes(bytes);
                    var image = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    image.Freeze();
                    return image;
                }
            }
        }
    }
}
