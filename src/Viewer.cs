using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace CollaViewer
{
    sealed class Viewer
    {
        enum Fit { Ink, Page, Width, Manual }
        Fit mode = Fit.Page;
        readonly string cloud = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "iCloudDrive", "iCloud~CollaNote", "All Notes");
        readonly PaperView paper = new PaperView();
        readonly ScrollViewer viewport;
        readonly ListBox list;
        readonly TreeView folders;
        readonly TextBox search;
        LibraryMonitor monitor;
        string version;
        bool scanning, loading, retrying;
        DateTime? missingSince;
        NoteLibrary library = new NoteLibrary();
        string folderPath = "";
        string root;
        string active;
        int currentPage { get { return paper.Current; } }
        int pageCount { get { return paper.Total; } }
        bool resizing;
        int scanId, loadId;
        bool updating;
        Point? drag;
        double dragX, dragY;
        public readonly Window Window;

        T Get<T>(string id) where T : FrameworkElement { return (T)Window.FindName(id); }
        Button Button(string id) { return Get<Button>(id); }
        void Text(string id, string text) { Get<TextBlock>(id).Text = text; }
        void Show(string id, bool visible)
        {
            Get<FrameworkElement>(id).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public Viewer(string start)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window = (Window)XamlReader.Load(stream);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            {
                var icon = new System.Windows.Media.Imaging.IconBitmapDecoder(stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                Window.Icon = icon.Frames.Last();
            }
            list = Get<ListBox>("Notes");
            folders = Get<TreeView>("Folders");
            folders.SelectedItemChanged += delegate
            {
                var folder = folders.SelectedItem as NoteFolder;
                if (updating || folder == null || folder.RelativePath == folderPath) return;
                folderPath = folder.RelativePath;
                Filter();
            };
            Window.SizeChanged += delegate { folders.MaxHeight = Math.Max(72, Math.Min(260, (Window.ActualHeight - 360) * .48)); };
            search = Get<TextBox>("Search");
            viewport = Get<ScrollViewer>("Viewport");
            Get<Border>("Paper").Child = paper;
            paper.Changed += UpdatePageInfo;
            viewport.ScrollChanged += delegate { UpdateVisiblePages(); };
            Button("OpenFolder").Click += delegate { ChooseFolder(); };
            Button("OpenFile").Click += delegate { ChooseFile(); };
            Button("Refresh").Click += delegate { Refresh(); };
            Button("Library").Click += delegate { if (Directory.Exists(cloud)) Open(cloud); else ChooseFolder(); };
            Button("Toggle").Click += delegate { Show("Sidebar", !Get<Border>("Sidebar").IsVisible); };
            Button("Next").Click += delegate { Move(1); };
            Button("Previous").Click += delegate { Move(-1); };
            Button("FitPage").Click += delegate { SetFit(Fit.Page); };
            Button("FitWidth").Click += delegate { SetFit(Fit.Width); };
            Button("FitInk").Click += delegate { SetFit(Fit.Ink); };
            Button("Minus").Click += delegate { Zoom(0.8); };
            Button("Plus").Click += delegate { Zoom(1.25); };
            Button("Zoom").Click += delegate { Zoom(1 / paper.Scale); };
            search.TextChanged += delegate { Show("Placeholder", search.Text.Length == 0); if (!updating) Filter(); };
            list.SelectionChanged += delegate
            {
                var item = list.SelectedItem as Note;
                if (!updating && item != null) Read(item, 0, false);
            };
            viewport.SizeChanged += delegate { if (mode != Fit.Manual) Layout(); };
            viewport.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(viewport));
                e.Handled = true;
            };
            var sheet = Get<Border>("Paper");
            sheet.Cursor = Cursors.Hand;
            sheet.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                drag = e.GetPosition(viewport);
                dragX = viewport.HorizontalOffset;
                dragY = viewport.VerticalOffset;
                sheet.CaptureMouse();
            };
            sheet.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!drag.HasValue) return;
                var delta = drag.Value - e.GetPosition(viewport);
                viewport.ScrollToHorizontalOffset(dragX + delta.X);
                viewport.ScrollToVerticalOffset(dragY + delta.Y);
            };
            sheet.MouseLeftButtonUp += delegate { sheet.ReleaseMouseCapture(); };
            sheet.LostMouseCapture += delegate { drag = null; };
            Window.PreviewKeyDown += OnKey;
            Window.Drop += delegate(object sender, DragEventArgs e)
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) Open(files[0]);
            };
            Window.Closed += delegate {
                ++scanId;
                ++loadId;
                paper.Clear();
                if (monitor != null) monitor.Dispose();
            };
            Window.Loaded += delegate { Open(start ?? (Directory.Exists(cloud) ? cloud : null)); };
            Message("Opening notes…", "");
        }

        void ChooseFolder()
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Choose a CollaNote library or a .cnote folder";
                dialog.ShowNewFolderButton = false;
                dialog.SelectedPath = Directory.Exists(root) ? root : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Open(dialog.SelectedPath);
            }
        }

        void ChooseFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog {
                Filter = "CollaNote files|*.cnote;*.cpage;*.zip;basenote.cdat;manifest.cnm"
            };
            if (dialog.ShowDialog(Window) == true) Open(dialog.FileName);
        }

        void Open(string path)
        {
            if (path != null)
            {
                path = Path.GetFullPath(path);
                if (File.Exists(path) && (path.EndsWith(".cdat", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".cnm", StringComparison.OrdinalIgnoreCase)))
                    path = Path.GetDirectoryName(path);
            }
            if (monitor != null) monitor.Dispose();
            monitor = null;
            loading = false;
            missingSince = null;
            version = null;
            root = path;
            active = null;
            Message("Opening notes…", "");
            updating = true;
            search.Clear();
            list.ItemsSource = null;
            folderPath = "";
            library = new NoteLibrary();
            folders.ItemsSource = null;
            Show("FolderPane", false);
            updating = false;
            Text("TitleText", "Your notes");
            bool hasCloud = Directory.Exists(cloud);
            Show("Library", hasCloud);
            Text("SourceName", root == cloud ? "iCloud Drive" : "Open iCloud notes");
            Button("Library").ToolTip = cloud;
            Get<TextBlock>("Count").ToolTip = root;
            Show("Monitor", root != null);
            if (root != null)
            {
                monitor = new LibraryMonitor(root, force => Refresh(true, force));
                Live("Watching folder");
            }
            Refresh();
        }

        void Live(string status, string error = null)
        {
            retrying = error != null;
            Text("LiveStatus", status);
            Get<System.Windows.Shapes.Ellipse>("Indicator").Fill = retrying ? Brushes.DarkOrange : Brushes.SeaGreen;
            Get<StackPanel>("Monitor").ToolTip = error ??
                "Watching local files for changes. iCloud controls when iPad edits arrive on this PC.";
        }

        void Retry(string reason)
        {
            Live("Retrying…", reason + " Checking again automatically.");
        }

        bool TemporarilyMissing()
        {
            if (!missingSince.HasValue) missingSince = DateTime.UtcNow;
            return DateTime.UtcNow - missingSince.Value < TimeSpan.FromSeconds(3);
        }

        async void Refresh(bool automatic = false, bool force = true)
        {
            if (automatic && (scanning || loading))
            {
                if (force) monitor.Schedule(true);
                return;
            }
            int id = ++scanId;
            int request = loadId;
            string source = root;
            string selected = active;
            if (source == null)
            {
                Message("Open your notes", "Choose a notes folder or drop a .cnote folder here. You can also open a single .cpage file.");
                return;
            }
            scanning = true;
            try
            {
                string observed = null;
                var found = await Task.Run(() => {
                    var items = NoteLibrary.Discover(source);
                    if (automatic && selected != null && !force)
                        observed = LibraryMonitor.Version(selected);
                    return items;
                });
                if (id != scanId) return;
                if (automatic && request != loadId)
                {
                    monitor.Schedule(force);
                    return;
                }
                if (automatic && pageCount > 0 && !found.Notes.Any(n => n.PathName == selected) && TemporarilyMissing())
                {
                    Retry("Waiting for the notebook to reappear.");
                    return;
                }
                bool reload = force || retrying || paper.NeedsRetry || observed != version;
                bool sameFolders = library.SameFolders(found);
                if (automatic && sameFolders && library.SameNotes(found))
                {
                    var note = list.SelectedItem as Note;
                    if (reload && note != null) Read(note, currentPage, true);
                    else if (note == null && retrying) Live("Watching folder");
                    return;
                }
                if (sameFolders)
                {
                    // Keep the tree's keyboard focus and scroll offset during ink saves.
                    library.Notes.Clear();
                    library.Notes.AddRange(found.Notes);
                }
                else UpdateFolders(found);
                Filter(reload);
            }
            catch (Exception ex)
            {
                if (id != scanId) return;
                Retry("Can’t access the folder. " + ex.Message);
                if (pageCount == 0) Message("Couldn’t open this folder", ex.Message);
            }
            finally { if (id == scanId) scanning = false; }
        }

        void UpdateFolders(NoteLibrary found)
        {
            // An iCloud refresh can replace the whole tree. Preserve the user's
            // location and fall back to the nearest surviving parent on deletion.
            foreach (var folder in found.Folders.Values)
            {
                NoteFolder previous;
                if (library.Folders.TryGetValue(folder.RelativePath, out previous))
                    folder.IsExpanded = previous.IsExpanded;
            }
            while (!found.Folders.ContainsKey(folderPath))
                folderPath = Path.GetDirectoryName(folderPath) ?? "";
            folderPath = found.Folders[folderPath].RelativePath;
            found.Folders[folderPath].IsSelected = true;
            updating = true;
            library = found;
            folders.ItemsSource = found.Roots;
            Show("FolderPane", found.Roots.Count > 1);
            updating = false;
        }

        void Filter(bool reload = false)
        {
            string query = search.Text.Trim();
            var folder = library.Folders[folderPath];
            var matches = library.Notes.Where(n => folder.Contains(n) &&
                n.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            var selection = matches.FirstOrDefault(n => n.PathName == active) ?? matches.FirstOrDefault();
            updating = true;
            list.ItemsSource = matches;
            list.SelectedItem = selection;
            updating = false;
            Text("Count", "NOTES    " + matches.Count);
            Get<TextBlock>("Count").ToolTip = folderPath == "" ? root : Path.Combine(root, folderPath);
            Text("Placeholder", folderPath == "" ? "Search notes" : "Search this folder");
            Show("NoNotes", matches.Count == 0);
            if (selection == null)
            {
                Live("Watching folder");
                active = null;
                if (monitor != null) monitor.ActivePath = null;
                bool empty = query.Length == 0;
                Text("NoNotes", empty ? "No notes in this folder" : "No results");
                Text("TitleText", folder.Name);
                Get<TextBlock>("TitleText").ToolTip = null;
                Message(empty ? "No notebooks in this folder" : "No matching notes",
                    empty ? "Notes will appear here when they sync." : "Try a different search or select All notes.");
                return;
            }
            list.ScrollIntoView(selection);
            bool same = selection.PathName == active && pageCount > 0;
            if (reload || !same) Read(selection, same ? currentPage : 0, same);
        }

        void Message(string heading, string detail)
        {
            ++loadId;
            loading = false;
            paper.Clear();
            Text("Status", "");
            Text("Headline", heading);
            Text("Hint", detail);
            Show("Message", true);
            Show("WarningBar", false);
            Show("Viewport", false);
            Show("Navigation", false);
            Get<StackPanel>("Tools").IsEnabled = false;
        }

        async void Read(Note note, int index, bool preserve)
        {
            active = note.PathName;
            monitor.ActivePath = active;
            if (!preserve)
            {
                missingSince = null;
                Live("Watching folder");
            }
            Text("TitleText", note.Name);
            Get<TextBlock>("TitleText").ToolTip = active;
            if (!preserve) Message("Opening note…", "");
            int id = ++loadId;
            loading = true;
            try
            {
                string observed = null;
                var page = await Task.Run(() => {
                    observed = LibraryMonitor.Version(note.PathName);
                    return Notebook.Load(note.PathName, index);
                });
                if (id != loadId) return;
                if (preserve && page.Total < pageCount && TemporarilyMissing())
                {
                    Retry("Waiting for all pages to arrive.");
                    return;
                }
                bool keepPosition = preserve && pageCount > 0 && page.Paper == paper.Paper &&
                    (mode != Fit.Ink || currentPage != index);
                double oldOffset = viewport.VerticalOffset;
                bool countChanged = pageCount != page.Total;
                version = observed;
                missingSince = null;
                if (preserve) Live("Updated " + DateTime.Now.ToString("HH:mm:ss"));
                else Live("Watching folder");
                paper.SetDocument(active, page);
                Show("Message", false);
                Show("Viewport", true);
                Show("Navigation", true);
                Get<StackPanel>("Tools").IsEnabled = true;
                if (!preserve && mode == Fit.Manual) mode = Fit.Page;
                UpdatePageInfo();
                resizing = true;
                Window.UpdateLayout();
                resizing = false;
                if (keepPosition)
                {
                    Resize(paper.Scale, mode);
                    // WPF can stick to the new end when iCloud appends a sheet.
                    if (countChanged) viewport.ScrollToVerticalOffset(oldOffset);
                    UpdateVisiblePages();
                }
                else Layout();
            }
            catch (Exception ex)
            {
                if (id != loadId) return;
                Retry("Can’t read the latest page. " + ex.Message);
                if (pageCount == 0) Message("Couldn’t read this page", ex.Message + " Check that the note is downloaded.");
            }
            finally { if (id == loadId) loading = false; }
        }

        void UpdateVisiblePages()
        {
            if (resizing || pageCount == 0 || !viewport.IsVisible) return;
            var top = viewport.TranslatePoint(new Point(), paper).Y;
            paper.UpdateRange(top, viewport.ViewportHeight);
        }

        void UpdatePageInfo()
        {
            var page = paper.Page;
            Text("Number", "Page " + (currentPage + 1) + " of " + pageCount);
            Button("Previous").IsEnabled = currentPage > 0;
            Button("Next").IsEnabled = currentPage + 1 < pageCount;
            bool readable = page != null && page.Error == null;
            Button("FitInk").IsEnabled = readable && page.Ink.Count > 0;
            Text("Status", readable ? page.Ink.Count + (page.Ink.Count == 1 ? " stroke" : " strokes") : "");
            string warning = page == null ? null : page.Error ?? page.Warning;
            Show("WarningBar", warning != null);
            Text("Warning", warning);
            if (paper.NeedsRetry)
                Retry("A page is unavailable. Showing the last readable version where possible.");
        }

        void Move(int delta)
        {
            int next = currentPage + delta;
            if (next < 0 || next >= pageCount) return;
            double offset = Math.Max(0, (viewport.ViewportHeight - paper.PageHeight) / 2);
            viewport.ScrollToVerticalOffset(24 + next * paper.Pitch - offset);
        }

        void SetFit(Fit fit) { mode = fit; Layout(); }

        void Layout()
        {
            if (resizing || pageCount == 0 || viewport.ActualWidth < 100) return;
            int index = currentPage;
            var page = paper.Page;
            double w = viewport.ActualWidth - 50, h = viewport.ActualHeight - 50;
            var bounds = new Rect(paper.Paper);
            Fit fit = mode;
            if (fit == Fit.Ink && (page == null || page.Error != null || page.Ink.Count == 0)) fit = Fit.Page;
            if (fit == Fit.Ink)
            {
                bounds = page.Ink.Lines.Bounds;
                bounds.Inflate(Math.Max(18, bounds.Width * .08), Math.Max(18, bounds.Height * .08));
                bounds.Intersect(new Rect(paper.Paper));
                if (bounds.IsEmpty || bounds.Width == 0 || bounds.Height == 0) bounds = new Rect(paper.Paper);
            }
            if (fit == Fit.Width || pageCount > 1) w -= SystemParameters.VerticalScrollBarWidth;
            double scale = fit == Fit.Width ? w / bounds.Width : Math.Min(w / bounds.Width, h / bounds.Height);
            if (fit == Fit.Manual) scale = paper.Scale;
            Resize(fit == Fit.Ink ? Math.Min(scale, 5) : scale, fit);
            if (fit != Fit.Manual)
            {
                viewport.ScrollToHorizontalOffset(24 + (bounds.X + bounds.Width / 2) * paper.Scale - viewport.ViewportWidth / 2);
                double center = 24 + (bounds.Y + bounds.Height / 2) * paper.Scale - viewport.ViewportHeight / 2;
                viewport.ScrollToVerticalOffset(index * paper.Pitch + (fit == Fit.Width ? 0 : center));
            }
            UpdateVisiblePages();
        }

        void Resize(double scale, Fit fit)
        {
            resizing = true;
            paper.Resize(Math.Max(.005, Math.Min(8, scale)));
            Button("Zoom").Content = paper.Scale.ToString("0%");
            Button("Minus").IsEnabled = paper.Scale > .005;
            Button("Plus").IsEnabled = paper.Scale < 8;
            foreach (Fit option in new[] { Fit.Ink, Fit.Width, Fit.Page })
            {
                var b = Button("Fit" + option);
                b.Background = option == fit ? new SolidColorBrush(Color.FromRgb(226, 238, 255)) : Brushes.Transparent;
                b.Foreground = option == fit ? (Brush)Window.FindResource("Blue") : (Brush)Window.FindResource("Muted");
            }
            viewport.UpdateLayout();
            resizing = false;
        }

        void Zoom(double factor, Point? mouse = null)
        {
            if (pageCount == 0) return;
            var anchor = mouse ?? new Point(viewport.ViewportWidth / 2, viewport.ViewportHeight / 2);
            var position = viewport.TranslatePoint(anchor, paper);
            int index = paper.IndexAt(position.Y);
            double localY = position.Y - index * paper.Pitch;
            double previous = paper.Scale;
            mode = Fit.Manual;
            Resize(previous * factor, mode);
            viewport.ScrollToHorizontalOffset(24 + position.X * paper.Scale / previous - anchor.X);
            viewport.ScrollToVerticalOffset(24 + index * paper.Pitch + localY * paper.Scale / previous - anchor.Y);
            UpdateVisiblePages();
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.O: ChooseFile(); break;
                    case Key.F: Show("Sidebar", true); search.Focus(); search.SelectAll(); break;
                    case Key.B: Show("Sidebar", !Get<Border>("Sidebar").IsVisible); break;
                    case Key.I: SetFit(Fit.Ink); break;
                    case Key.D0: SetFit(Fit.Page); break;
                    case Key.D1: Zoom(1 / paper.Scale); break;
                    case Key.OemPlus: case Key.Add: Zoom(1.25); break;
                    case Key.OemMinus: case Key.Subtract: Zoom(.8); break;
                    default: return;
                }
            }
            else if (e.Key == Key.O && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) ChooseFolder();
            else if (e.Key == Key.F5) Refresh();
            else if (e.Key == Key.Escape && search.IsFocused) search.Clear();
            else if (e.Key == Key.PageDown) Move(1);
            else if (e.Key == Key.PageUp) Move(-1);
            else return;
            e.Handled = true;
        }

        void EnableUpdates(Updates updates)
        {
            var button = Button("UpdateButton");
            string label = "v" + updates.Current.ToString(3) + "   ·   Check for updates";
            button.Content = label;
            var daily = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromDays(1) };
            Action<bool> check = async manual =>
            {
                if (!button.IsEnabled) return;
                button.IsEnabled = false;
                if (manual) button.Content = "Checking for updates…";
                try
                {
                    bool ready = await Task.Run(() => updates.Check());
                    if (ready)
                    {
                        button.Content = "Update ready   ·   Reopen to apply";
                        button.ToolTip = "The new version will open automatically next time.";
                        daily.Stop();
                        return;
                    }
                    button.Content = manual ? "Up to date   ·   v" + updates.Current.ToString(3) : label;
                    button.ToolTip = "Checks automatically on launch and daily.";
                }
                catch (Exception)
                {
                    button.Content = manual ? "Update unavailable   ·   Retry" : label;
                    button.ToolTip = "Couldn’t retrieve a verified release. The current version will keep working.";
                }
                button.IsEnabled = true;
            };
            button.Click += delegate { check(true); };
            daily.Tick += delegate { check(false); };
            Window.Loaded += delegate { daily.Start(); check(false); };
            Window.Closed += delegate { daily.Stop(); };
        }

        [STAThread]
        static void Main(string[] args)
        {
            var install = Install.ForUser();
            if (args.Length == 1 && args[0] == "--uninstall")
            {
                install.Uninstall();
                return;
            }
            var updates = Updates.ForUser();
            if (updates.Launch(args) || install.Start(args)) return;
            var app = new Application();
            var viewer = new Viewer(args.Length == 0 ? null : args[0]);
            viewer.EnableUpdates(updates);
            app.Run(viewer.Window);
        }
    }
}
