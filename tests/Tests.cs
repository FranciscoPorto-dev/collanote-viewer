using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CollaViewer
{
    static partial class Tests
    {
        static void Check(bool yes, string message)
        {
            if (!yes) throw new Exception(message);
            Console.WriteLine("OK  " + message);
        }

        static byte[] Field(int no, params byte[][] parts)
        {
            var bytes = parts.SelectMany(p => p).ToArray();
            return new[] { (byte)(no * 8 + 2), checked((byte)bytes.Length) }.Concat(bytes).ToArray();
        }

        static byte[] Float(int no, float x)
        {
            return new[] { (byte)(no * 8 + 5) }.Concat(BitConverter.GetBytes(x)).ToArray();
        }

        static string SamplePage(float endX = 400)
        {
            byte[] line = Field(1, Field(2, Float(1, 120), Float(2, 200)),
                Field(2, Float(1, endX), Float(2, 510)),
                Field(3, Float(1, 4), Field(2, Float(3, 1), Float(4, .5f))),
                new byte[] { 48, 0 });
            byte[] dot = Field(1, Field(2, Float(1, 350), Float(2, 200)));
            return "{\"_dkDrawing\":[\"" + Convert.ToBase64String(line) + "\",\"" +
                Convert.ToBase64String(dot) + "\"],\"strokeCountBeforeSaving\":2}";
        }

        static string TestFiles(string temp)
        {
            string note = Path.Combine(temp, "Library", "Test.cnote");
            Directory.CreateDirectory(note);
            File.WriteAllText(Path.Combine(note, "basenote.cdat"), "{\"size\":[600,800]}");
            File.WriteAllText(Path.Combine(note, "10.cpage"), "{\"strokeCountBeforeSaving\":0,\"attachments\":[{}]}");
            File.WriteAllText(Path.Combine(note, "2.cpage"), SamplePage());
            Check(NoteLibrary.Discover(temp).Notes.Single().PathName == note, "Nested library");
            var page = Notebook.Load(note, 0);
            Check(page.Paper == new Size(600, 800) && page.Total == 2 && page.Ink.Count == 2, "Numeric order, paper size, line and dot");
            var line = (GeometryDrawing)page.Ink.Lines.Children[0];
            Check(line.Pen.Thickness == 4 && ((SolidColorBrush)line.Pen.Brush).Color == Color.FromArgb(128,0,0,255), "Ink width and RGBA");
            Check(page.Ink.Lines.Bounds.Contains(120, 200) && page.Ink.Lines.Bounds.Contains(400, 510), "Stroke extents");
            Check(Notebook.Load(note, 1).Warning.Contains("attachments"), "Unsupported attachment warning");
            Check(Notebook.Load(Path.Combine(note, "2.cpage"), 0).Total == 1, "Single page");
            string zip = Path.Combine(temp, "Archive.zip");
            using (var stream = File.Create(zip))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (string file in Directory.GetFiles(note))
                using (var output = archive.CreateEntry("nested.cnote/" + Path.GetFileName(file)).Open())
                using (var input = File.OpenRead(file)) input.CopyTo(output);
            }
            Check(Notebook.Load(zip, 0).Ink.Count == 2, "Zipped notebook");
            bool rejected = false;
            try { new Ink().Add("CvgB"); } catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Truncated data rejected");
            return note;
        }

        sealed class ReleaseFeed : HttpMessageHandler
        {
            public string Manifest;
            public byte[] Binary;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var response = new HttpResponseMessage();
                if (request.RequestUri.AbsolutePath.EndsWith("/update.json"))
                    response.Content = new StringContent(Manifest);
                else if (request.RequestUri.AbsolutePath.EndsWith("/CollaNoteViewer.exe"))
                    response.Content = new ByteArrayContent(Binary);
                else throw new InvalidOperationException();
                return Task.FromResult(response);
            }
        }

        static async Task TestUpdates(string temp)
        {
            string dir = Path.Combine(temp, "Updates");
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CollaNoteViewer.exe");
            byte[] binary = File.ReadAllBytes(exe);
            var version = System.Reflection.AssemblyName.GetAssemblyName(exe).Version;
            using (var signer = new RSACryptoServiceProvider(2048, new CspParameters(24) {
                Flags = CspProviderFlags.CreateEphemeralKey }))
            {
                var updates = new Updates(dir, signer.ToXmlString(false), new Version(0, 0, 0, 0));
                byte[] sig = signer.SignData(binary, "SHA256");
                var feed = new ReleaseFeed { Binary = binary, Manifest =
                    "{\"version\":\"" + version.ToString(3) + "\",\"signature\":\"" + Convert.ToBase64String(sig) + "\"}" };
                Check(await updates.Check(feed), "Newer release detected and downloaded from simulated feed");
                string candidate = null;
                Check(updates.UseNewer(path => { candidate = path; return true; }), "Verified release selected on next launch");
                Check(!new Updates(dir, signer.ToXmlString(false), version).UseNewer(path => true), "No relaunch for current version");
                Check(!new Updates(dir, signer.ToXmlString(false), new Version(99,0,0,0)).UseNewer(path => true), "No downgrade");
                binary[0] ^= 1;
                File.WriteAllBytes(candidate, binary);
                Check(!updates.UseNewer(path => true), "Modified cache ignored on launch");
                bool rejected = false;
                try { updates.Stage(version, binary, sig); }
                catch (CryptographicException) { rejected = true; }
                Check(rejected, "Corrupted download rejected");
                binary[0] ^= 1;
                updates.Stage(version, binary, sig);
                Check(updates.UseNewer(path => true), "Verified redownload repairs cache");
            }
        }

        static void TestInstall(string temp)
        {
            string source = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string download = Path.Combine(temp, "Download.exe"), home = Path.Combine(temp, "Ghi chú 手書き", "App");
            string programs = Path.Combine(temp, "Start"), key = @"Software\CollaNoteViewer.Tests." + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(programs);
            File.Copy(source, download);
            File.WriteAllText(Path.Combine(temp, "note"), "keep");
            var install = new Install(download, home, programs, key);
            try
            {
                Check(install.Ensure() && File.ReadAllBytes(install.Target).SequenceEqual(File.ReadAllBytes(source)), "Download installed");
                Check(!install.Ensure(), "Same version is not reinstalled");
                File.Delete(download);
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                Check((string)shell.NameSpace(programs).ParseName(Path.GetFileName(install.Shortcut)).GetLink.Path == install.Target && File.Exists(install.Target),
                    "Start shortcut opens the installed copy after the download is deleted");
                using (var entry = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                    Check((string)entry.GetValue("UninstallString") == "\"" + install.Target + "\" --uninstall", "Listed in Installed apps");

                File.Delete(install.Shortcut);
                Check(!new Install(install.Target, home, programs, key).Ensure() && !File.Exists(install.Shortcut), "Removed shortcut stays removed on normal launches");

                // Stand in for an older launcher that is still open: a running image can be renamed, not overwritten.
                File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), install.Target, true);
                using (var running = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(install.Target, "-n 30 127.0.0.1") {
                    UseShellExecute = false, CreateNoWindow = true }))
                {
                    try { Check(new Install(source, home, programs, key).Ensure(), "Running older version replaced"); }
                    finally { running.Kill(); running.WaitForExit(); }
                }
                Check(File.ReadAllBytes(install.Target).SequenceEqual(File.ReadAllBytes(source)) && File.Exists(install.Shortcut), "Replacement is complete");

                Directory.CreateDirectory(Path.Combine(home, "Updates", "1.0.0"));
                File.WriteAllText(Path.Combine(home, Settings.FileName), "{}");
                install.Remove();
                using (var entry = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                    Check(entry == null && !Directory.Exists(home) && !File.Exists(install.Shortcut) && File.Exists(Path.Combine(temp, "note")), "Uninstall removes only the app");
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); }
        }

        static void Click(Window window, string name)
        {
            var button = (Button)window.FindName(name);
            Check(button.IsEnabled, name + " available");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        static async Task WaitFor(Func<bool> ready)
        {
            for (int i = 0; i < 200; i++)
            {
                if (ready()) return;
                await Task.Delay(50);
            }
            throw new Exception("Timed out waiting for viewer");
        }

        static TreeViewItem FolderItem(ItemsControl parent, string name)
        {
            parent.UpdateLayout();
            var folder = parent.Items.Cast<NoteFolder>().Single(item => item.Name == name);
            return (TreeViewItem)parent.ItemContainerGenerator.ContainerFromItem(folder);
        }

        static void AddNote(string parent, string name, float x)
        {
            string note = Path.Combine(parent, name + ".cnote");
            Directory.CreateDirectory(note);
            File.WriteAllText(Path.Combine(note, "0.cpage"), SamplePage(x));
        }

        static async Task TestFolders(string root)
        {
            string nested = Path.Combine(root, "Math", "Calculus");
            string empty = Path.Combine(root, "Empty");
            Directory.CreateDirectory(empty);
            File.WriteAllText(Path.Combine(empty, "cover.png"), "");
            AddNote(nested, "Week 1", 410);
            AddNote(nested, "Week 2", 510);
            AddNote(Path.Combine(root, "Maths"), "Week 1", 450);
            AddNote(root, "Index", 380);
            var win = new Viewer(root).Window;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -20000;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            win.Show();
            try
            {
                var tree = (TreeView)win.FindName("Folders");
                var notes = (ListBox)win.FindName("Notes");
                var paper = (PaperView)((Border)win.FindName("Paper")).Child;
                await WaitFor(() => tree.SelectedItem != null && paper.Page != null);
                Check(tree.Items.Count == 4 && notes.Items.Count == 4, "All notes includes root and nested notebooks");
                var math = FolderItem(tree, "Math");
                math.IsSelected = true;
                Check(notes.Items.Count == 2 && ((NoteFolder)tree.SelectedItem).Count == 2, "Folder excludes siblings with similar names");
                math.IsExpanded = true;
                FolderItem(math, "Calculus").IsSelected = true;
                var search = (TextBox)win.FindName("Search");
                search.Text = "week 1";
                Check(notes.Items.Count == 1, "Search stays within the selected folder");
                search.Clear();
                notes.SelectedItem = notes.Items.Cast<Note>().Single(n => n.Name == "Week 2");
                await WaitFor(() => paper.Page != null && paper.Page.Ink.Lines.Bounds.Right > 500);
                Check(paper.Page.SourceName.StartsWith(nested), "Opens selected nested notebook");
                Directory.CreateDirectory(Path.Combine(root, "New"));
                await WaitFor(() => tree.Items.Count == 5);
                Check(FolderItem(tree, "Math").IsExpanded && tree.SelectedItem != null &&
                    ((NoteFolder)tree.SelectedItem).Name == "Calculus" && ((Note)notes.SelectedItem).Name == "Week 2",
                    "Folder-only sync preserves expansion, selection and open note");
                FolderItem(tree, "Empty").IsSelected = true;
                Check(notes.Items.Count == 0 && paper.Page == null, "Cover-only folder remains visible and empty");
                AddNote(empty, "New arrival", 530);
                await WaitFor(() => notes.Items.Count == 1 && paper.Page != null);
                Check(((Note)notes.SelectedItem).Name == "New arrival", "First synced notebook appears in selected folder");
                FolderItem(tree, "All notes").IsSelected = true;
                Check(notes.Items.Count == 5, "Return to the complete library");
                FolderItem(tree, "New").IsSelected = true;
                Directory.Delete(Path.Combine(root, "New"));
                await WaitFor(() => tree.Items.Count == 4 && tree.SelectedItem != null);
                Check(((NoteFolder)tree.SelectedItem).RelativePath == "" && notes.Items.Count == 5,
                    "Removing the selected empty folder returns to All notes");
            }
            finally { win.Close(); }
        }

        static async Task TestLiveUpdates(string library, string note)
        {
            var viewer = new Viewer(library);
            var win = viewer.Window;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -20000;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            win.Show();
            try
            {
                var scroll = (ScrollViewer)win.FindName("Viewport");
                var paper = (PaperView)((Border)win.FindName("Paper")).Child;
                var status = (TextBlock)win.FindName("LiveStatus");
                string path = Path.Combine(note, "2.cpage");
                await WaitFor(() => paper.Page != null);
                Click(win, "FitWidth");
                scroll.ScrollToVerticalOffset(170);
                await Task.Delay(200);
                double scale = paper.Scale;
                var original = paper.Page;
                File.WriteAllText(path, "{");
                await WaitFor(() => status.Text.Contains("Retrying"));
                Check(paper.Page == original, "Partial save keeps the previous page visible");
                File.WriteAllText(path + ".tmp", SamplePage(450));
                File.Replace(path + ".tmp", path, null);
                await WaitFor(() => paper.Page != null && paper.Page.Ink.Lines.Bounds.Right > 449);
                Check(status.Text.StartsWith("Updated") && scroll.VerticalOffset == 170 &&
                    paper.Scale == scale, "Replacement file refreshes in place at fit width");
                Click(win, "Plus");
                await Task.Delay(150);
                scale = paper.Scale;
                double x = scroll.HorizontalOffset, y = scroll.VerticalOffset;
                for (int i = 0; i < 10; i++)
                {
                    File.WriteAllText(path, SamplePage(500 + i));
                    await Task.Delay(80);
                }
                await WaitFor(() => paper.Page != null && paper.Page.Ink.Lines.Bounds.Right > 510);
                Check(scroll.HorizontalOffset == x && scroll.VerticalOffset == y && paper.Scale == scale,
                    "Rapid edits preserve manual zoom and both scroll offsets");
                await Task.Delay(700);
                // Simulate a provider that changes a file without sending a Windows event.
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic;
                var monitor = typeof(Viewer).GetField("monitor", flags).GetValue(viewer);
                var watcher = (FileSystemWatcher)typeof(LibraryMonitor).GetField("watcher", flags).GetValue(monitor);
                watcher.EnableRaisingEvents = false;
                File.WriteAllText(path, SamplePage(400) + " ");
                await WaitFor(() => paper.Page != null && paper.Page.Ink.Lines.Bounds.Right < 410);
                Check(true, "Polling catches edits without watcher events");
            }
            finally { win.Close(); }
        }

        static async Task TestWindow(string path, bool real)
        {
            var win = new Viewer(path).Window;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.Left = -20000;
            win.ShowInTaskbar = false;
            win.ShowActivated = false;
            win.Show();
            try
            {
                var scroll = (ScrollViewer)win.FindName("Viewport");
                var paper = (PaperView)((Border)win.FindName("Paper")).Child;
                await WaitFor(() => paper.Page != null);
                await Task.Delay(300);
                var page = paper.Page;
                Console.WriteLine("Loaded {0} strokes on {1} x {2}, scale {3}", page.Ink.Count, page.Paper.Width, page.Paper.Height, paper.Scale);
                var origin = paper.TranslatePoint(new Point(), scroll);
                Check(origin.X >= 20 && origin.Y >= 20 &&
                    origin.X + paper.ActualWidth <= scroll.ViewportWidth - 20 &&
                    origin.Y + paper.PageHeight <= scroll.ViewportHeight - 20, "All four paper edges visible on open");
                var sheet = (Border)win.FindName("Paper");
                Check(Math.Abs(sheet.ActualWidth - paper.Width) < 1 && Math.Abs(sheet.ActualHeight - paper.Height) < 1 &&
                    Math.Abs(paper.Width / paper.PageHeight - page.Paper.Width / page.Paper.Height) < .001,
                    "Saved page proportions preserved");
                if (real)
                {
                    var view = (FrameworkElement)win.Content;
                    var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var file = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview.png"))) png.Save(file);
                }
                if (page.Ink.Count > 0)
                {
                    Click(win, "FitInk");
                    await Task.Delay(150);
                    var ink = page.Ink.Lines.Bounds;
                    var center = paper.TranslatePoint(new Point((ink.X + ink.Width/2)*paper.Scale,
                        (ink.Y + ink.Height/2)*paper.Scale), scroll);
                    Check(page.Ink.Count > 0 && Math.Abs(center.X - scroll.ViewportWidth/2) < 4 &&
                        Math.Abs(center.Y - scroll.ViewportHeight/2) < 4, "Ink centered in viewport");
                }
                else Check(!((Button)win.FindName("FitInk")).IsEnabled, "Blank page disables fit ink");
                Click(win, "FitPage");
                await Task.Delay(150);
                Check(scroll.ScrollableWidth == 0 && paper.PageHeight <= scroll.ViewportHeight, "Entire page fits");
                if (paper.Total > 1)
                {
                    await WaitFor(() => paper.At(1) != null);
                    Check(scroll.ScrollableHeight > 0 && paper.At(1).Error == null, "Next sheet loaded in the same viewport");
                    scroll.ScrollToVerticalOffset(paper.Pitch * .55);
                    await WaitFor(() => paper.Current == 1);
                    var top = paper.TranslatePoint(new Point(), scroll).Y;
                    Check(top + paper.PageHeight > 0 && top + paper.Pitch < scroll.ViewportHeight &&
                        ((TextBlock)win.FindName("Number")).Text.StartsWith("Page 2 of"), "Two pages visible at once, counter follows scrolling");
                    Console.WriteLine("Second page: {0} strokes", paper.Page.Ink.Count);
                    var centerPoint = new Point(scroll.ViewportWidth / 2, scroll.ViewportHeight / 2);
                    var oldY = (scroll.TranslatePoint(centerPoint, paper).Y - paper.Pitch) / paper.Scale;
                    Click(win, "Plus");
                    await Task.Delay(150);
                    var newY = (scroll.TranslatePoint(centerPoint, paper).Y - paper.Pitch) / paper.Scale;
                    Check(Math.Abs(newY - oldY) < 3, "Zoom stays anchored on page two");
                    scroll.ScrollToVerticalOffset(0);
                    await WaitFor(() => paper.Current == 0);
                }
                Click(win, "FitWidth");
                await Task.Delay(150);
                Check(scroll.ScrollableWidth == 0 && scroll.VerticalOffset == 0, "Fit width");
                double before = paper.Scale;
                Click(win, "Plus");
                Check(paper.Scale > before, "Manual zoom");
                if (!real)
                {
                    Click(win, "Next");
                    await WaitFor(() => paper.Page != null && paper.Page.Index == 1);
                    Click(win, "Previous");
                    await WaitFor(() => paper.Page != null && paper.Page.Index == 0);
                    var search = (TextBox)win.FindName("Search");
                    search.Text = "absent";
                    Check(paper.Page == null, "Empty search");
                    search.Clear();
                    await WaitFor(() => paper.Page != null);
                    File.WriteAllText(Path.Combine(path, "3.cpage"), "{");
                    await WaitFor(() => paper.Page != null && paper.Page.Total == 3);
                    Check(true, "File watcher refresh");
                    Click(win, "Next");
                    await WaitFor(() => ((TextBlock)win.FindName("Number")).Text == "Page 2 of 3");
                    await WaitFor(() => paper.Page != null && paper.Page.Error != null);
                    Check(scroll.IsVisible && ((Border)win.FindName("WarningBar")).IsVisible, "Broken page shows an inline warning");
                    Click(win, "Next");
                    await WaitFor(() => paper.Page != null && paper.Page.Index == 2);
                    Check(true, "Navigation past a broken page");
                    Click(win, "FitPage");
                    await Task.Delay(150);
                    double position = scroll.VerticalOffset;
                    File.WriteAllText(Path.Combine(path, "11.cpage"), SamplePage());
                    await WaitFor(() => paper.Total == 4 && paper.At(3) != null);
                    await Task.Delay(150);
                    Console.WriteLine("Append offset {0} to {1}, page {2}", position, scroll.VerticalOffset, paper.Current);
                    Check(paper.Current == 2 && Math.Abs(position - scroll.VerticalOffset) < 1,
                        "Appending a page keeps the view on the original sheet");
                    scroll.ScrollToEnd();
                    await WaitFor(() => paper.Current == 3 && paper.Page != null);
                    Check(paper.Page.Ink.Count == 2 && paper.At(0) == null, "Scrolled to new ink and released distant sheet");
                    File.WriteAllText(Path.Combine(path, "11.cpage"), SamplePage(555));
                    await WaitFor(() => paper.Page != null && paper.Page.Ink.Lines.Bounds.Right > 554);
                    Check(paper.Current == 3, "Live refresh stays on the newly added page");
                }
            }
            finally { win.Close(); }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            string group = args.Length == 0 ? "" : args[0], temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            Directory.CreateDirectory(temp);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Startup += async delegate
            {
                try
                {
                    // Each group runs in its own process and folder, so build.ps1 can run them together.
                    switch (group)
                    {
                        case "app":
                            await TestUpdates(temp);
                            TestInstall(Directory.CreateDirectory(Path.Combine(temp, "Install")).FullName);
                            TestSettings(temp);
                            TestThemes();
                            break;
                        case "live": await TestLiveUpdates(temp, TestFiles(temp)); break;
                        case "window": await TestWindow(TestFiles(temp), false); break;
                        case "folders": await TestFolders(Path.Combine(temp, "Folders")); break;
                        case "pdf": TestInk(); TestPdf(temp); await TestPdfWindow(temp); break;
                        case "export": await TestExport(temp); break;
                        case "navigation": await TestNavigation(temp); break;
                        case "sample": await TestWindow(args[1], true); break;
                        default: throw new ArgumentException("Unknown test group: " + group);
                    }
                    app.Shutdown(0);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
                finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
            };
            return app.Run();
        }
    }
}
