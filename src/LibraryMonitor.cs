using System;
using System.IO;
using System.Linq;
using System.Windows.Threading;

namespace CollaViewer
{
    // Notifications keep live edits responsive. Periodic metadata checks also cover
    // lost notifications, offline folders, and a watcher invalidated by a rename.
    sealed class LibraryMonitor : IDisposable
    {
        readonly string source;
        readonly Dispatcher dispatcher;
        readonly DispatcherTimer batch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        readonly DispatcherTimer poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        readonly Action<bool> check;
        FileSystemWatcher watcher;
        bool disposed;
        bool contentEvent;
        public string ActivePath { get; set; }

        public LibraryMonitor(string path, Action<bool> onCheck)
        {
            source = path;
            check = onCheck;
            dispatcher = Dispatcher.CurrentDispatcher;
            batch.Tick += delegate {
                batch.Stop();
                bool force = contentEvent;
                contentEvent = false;
                check(force);
            };
            poll.Tick += delegate {
                if (watcher == null) StartWatching();
                if (!batch.IsEnabled) check(false);
            };
            StartWatching();
            poll.Start();
        }

        void StartWatching()
        {
            try
            {
                bool folder = Directory.Exists(source);
                string dir = folder ? source : Path.GetDirectoryName(source);
                if (dir == null || !Directory.Exists(dir)) return;
                watcher = new FileSystemWatcher(dir) {
                    IncludeSubdirectories = folder,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                   NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes
                };
                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += Changed;
                watcher.Error += Failed;
                watcher.EnableRaisingEvents = true;
            }
            catch (IOException) { StopWatching(); }
            catch (UnauthorizedAccessException) { StopWatching(); }
            catch (ArgumentException) { StopWatching(); }
            catch (System.ComponentModel.Win32Exception) { StopWatching(); }
        }

        void StopWatching()
        {
            if (watcher != null) watcher.Dispose();
            watcher = null;
        }

        void Failed(object sender, ErrorEventArgs args)
        {
            dispatcher.BeginInvoke(new Action(delegate {
                if (disposed || watcher != sender) return;
                StopWatching();
                Schedule(true);
            }));
        }

        void Changed(object sender, FileSystemEventArgs args)
        {
            var renamed = args as RenamedEventArgs;
            if (args.ChangeType == WatcherChangeTypes.Changed && !IsContent(args.FullPath)) return;
            dispatcher.BeginInvoke(new Action(delegate {
                if (!disposed && watcher == sender)
                    Schedule(AffectsSelection(args.FullPath) || (renamed != null && AffectsSelection(renamed.OldFullPath)));
            }));
        }

        bool AffectsSelection(string path)
        {
            if (ActivePath == null || !IsContent(path)) return false;
            return path.Equals(ActivePath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetDirectoryName(path), ActivePath, StringComparison.OrdinalIgnoreCase) ||
                (ActivePath.EndsWith(".cpage", StringComparison.OrdinalIgnoreCase) &&
                 Path.GetFileName(path).Equals("basenote.cdat", StringComparison.OrdinalIgnoreCase));
        }

        bool IsContent(string path)
        {
            return path.Equals(source, StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".cnote", StringComparison.OrdinalIgnoreCase) ||
                IsNoteFile(Path.GetFileName(path));
        }

        static bool IsNoteFile(string name)
        {
            return name.EndsWith(".cpage", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("basenote.cdat", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("manifest.cnm", StringComparison.OrdinalIgnoreCase);
        }

        // Do not restart the timer for every event. Continuous writes must still render.
        public void Schedule(bool force)
        {
            if (disposed) return;
            contentEvent |= force;
            batch.Start();
        }

        public void Dispose()
        {
            disposed = true;
            batch.Stop();
            poll.Stop();
            StopWatching();
        }

        // Only inspect file metadata in the open notebook. Avoid downloading ink
        // from every page of every iCloud notebook on each poll.
        public static string Version(string path)
        {
            var dir = new DirectoryInfo(path);
            if (dir.Exists)
                return string.Join("|", dir.EnumerateFiles().Where(f => IsNoteFile(f.Name))
                    .OrderBy(f => f.Name).Select(Stamp));
            var version = Stamp(new FileInfo(path));
            if (path.EndsWith(".cpage", StringComparison.OrdinalIgnoreCase))
                version += "|" + Stamp(new FileInfo(Path.Combine(Path.GetDirectoryName(path), "basenote.cdat")));
            return version;
        }

        static string Stamp(FileInfo file)
        {
            return file.Exists ? file.Name + ":" + file.Length + ":" + file.LastWriteTimeUtc.Ticks : "";
        }
    }
}
