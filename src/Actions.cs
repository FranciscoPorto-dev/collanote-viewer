using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CollaViewer
{
    // Menus, shortcuts, export and remembered preferences.
    sealed partial class Viewer
    {
        readonly DispatcherTimer toast = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        Action toastAction;
        CancellationTokenSource export;
        bool reading;
        WindowState beforeReading;

        MenuItem Item(string id) { return (MenuItem)Window.FindName(id); }

        void SetUpActions()
        {
            foreach (string id in new[] { "Share", "Menu" })
            {
                var button = Button(id);
                button.ContextMenu.PlacementTarget = button;
                button.ContextMenu.Placement = id == "Share" ? PlacementMode.Bottom : PlacementMode.Top;
                button.Click += delegate { button.ContextMenu.IsOpen = true; };
            }
            Item("ExportPdf").Click += delegate { ExportPdf(); };
            Item("ExportPng").Click += delegate { ExportPng(); };
            Item("CopyPage").Click += delegate { CopyPage(); };
            Item("Print").Click += delegate { Print(); };
            Item("Reveal").Click += delegate { Reveal(active); };
            Item("ShowHelp").Click += delegate { ShowHelp(true); };
            Item("ShowProject").Click += delegate { Process.Start("https://github.com/FranciscoPorto-dev/collanote-viewer"); };
            foreach (string name in new[] { "System", "Light", "Dark" })
            {
                string choice = name;
                Item("Theme" + choice).Click += delegate { settings.Theme = choice; ApplyTheme(); };
            }
            Button("HelpClose").Click += delegate { ShowHelp(false); };
            Get<Grid>("Help").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) { if (e.OriginalSource == sender) ShowHelp(false); };
            Get<ItemsControl>("Shortcuts").ItemsSource = Shortcuts;
            Button("Welcome").Click += delegate { ChooseFolder(); };
            Button("TogglePages").Click += delegate { settings.HidePages = Get<Border>("PagePane").IsVisible; ShowPages(); };
            Button("Reading").Click += delegate { ReadingMode(!reading); };
            Button("ToastClose").Click += delegate { HideToast(); };
            Button("ToastAction").Click += delegate { var action = toastAction; HideToast(); if (action != null) action(); };
            toast.Tick += delegate { HideToast(); };
            Button("Sort").Click += delegate { settings.SortByName = !settings.SortByName; ShowSort(); Filter(); };
            ShowSort();

            var pages = Get<ListBox>("Pages");
            pages.SelectionChanged += delegate { if (!strip.Selecting && pages.SelectedIndex >= 0) GoTo(pages.SelectedIndex); };
            Button("GoTo").Click += delegate { EditPage(true); };
            var box = Get<TextBox>("PageBox");
            box.LostKeyboardFocus += delegate { EditPage(false); };
            box.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Enter && e.Key != Key.Escape) return;
                int page;
                if (e.Key == Key.Enter && int.TryParse(box.Text.Trim(), out page)) GoTo(Math.Max(1, Math.Min(pageCount, page)) - 1);
                EditPage(false);
                e.Handled = true;
            };

            mode = SavedFit();
            Show("Sidebar", !settings.HideSidebar);
            RestoreWindow();
            Window.PreviewKeyDown += OnKey;
            Window.SizeChanged += delegate { ShowPages(); FitHeader(); };
            Window.SourceInitialized += delegate { Theme.TitleBar(Window, Theme.IsDark(settings.Theme)); };
            UserPreferenceChangedEventHandler preferences = delegate { Window.Dispatcher.BeginInvoke(new Action(ApplyTheme)); };
            SystemEvents.UserPreferenceChanged += preferences;
            Window.Closing += delegate { SaveWindow(); };
            Window.Closed += delegate
            {
                SystemEvents.UserPreferenceChanged -= preferences;
                toast.Stop();
                if (export != null) export.Cancel();
            };
            ApplyTheme();
        }

        static readonly KeyValuePair<string, string>[] Shortcuts = {
            Shortcut("Search notes", "Ctrl F"), Shortcut("Next / previous page", "Page Down / Page Up"),
            Shortcut("Open folder", "Ctrl Shift O"), Shortcut("First / last page", "Home / End"),
            Shortcut("Open file", "Ctrl O"), Shortcut("Go to page", "Ctrl G"),
            Shortcut("Show or hide notes", "Ctrl B"), Shortcut("Zoom", "Ctrl + / Ctrl −"),
            Shortcut("Show or hide pages", "Ctrl T"), Shortcut("Actual size", "Ctrl 1"),
            Shortcut("Reading mode", "F11"), Shortcut("Fit page", "Ctrl 0"),
            Shortcut("Export as PDF", "Ctrl E"), Shortcut("Fit width", "Ctrl 2"),
            Shortcut("Save page as image", "Ctrl Shift E"), Shortcut("Fit handwriting", "Ctrl I"),
            Shortcut("Copy page", "Ctrl C"), Shortcut("Refresh", "F5"),
            Shortcut("Print", "Ctrl P"), Shortcut("This list", "F1")
        };

        static KeyValuePair<string, string> Shortcut(string action, string keys)
        {
            return new KeyValuePair<string, string>(action, keys);
        }

        // Explorer's order, where "Week 2" comes before "Week 10".
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "StrCmpLogicalW")]
        static extern int NaturalCompare(string a, string b);

        void Start(string path)
        {
            if (path != null) Open(path);
            else if (settings.Root != null && Directory.Exists(settings.Root)) Open(settings.Root, settings.Note);
            else Open(Directory.Exists(cloud) ? cloud : null);
        }

        Fit SavedFit()
        {
            Fit fit;
            return Enum.TryParse(settings.Fit, out fit) && fit != Fit.Manual ? fit : Fit.Page;
        }

        void ApplyTheme()
        {
            Theme.Apply(Window, Theme.IsDark(settings.Theme));
            foreach (string name in new[] { "System", "Light", "Dark" })
                Item("Theme" + name).IsChecked = (settings.Theme ?? "System") == name;
        }

        void ShowSort()
        {
            Button("Sort").Content = settings.SortByName ? "Name" : "Recent";
            Button("Sort").ToolTip = settings.SortByName ? "Sorted by name. Click for most recent first." :
                "Most recent first. Click to sort by name.";
        }

        void ToggleSidebar()
        {
            settings.HideSidebar = Get<Border>("Sidebar").IsVisible;
            Show("Sidebar", !settings.HideSidebar);
            FitHeader();
        }

        void ShowPages()
        {
            Show("PagePane", !reading && !settings.HidePages && pageCount > 1 && Window.ActualWidth >= 1000);
            Button("TogglePages").IsEnabled = pageCount > 1 && Window.ActualWidth >= 1000;
        }

        void FitHeader()
        {
            bool room = Window.ActualWidth - (settings.HideSidebar ? 0 : 294) > 780;
            Show("FitPageLabel", room);
            Show("FitInkLabel", room);
        }

        void EditPage(bool editing)
        {
            var box = Get<TextBox>("PageBox");
            if (editing == box.IsVisible) return;
            if (editing && pageCount == 0) return;
            Show("PageBox", editing);
            Show("GoTo", !editing);
            if (!editing) { if (box.IsKeyboardFocused) viewport.Focus(); return; }
            box.Text = (currentPage + 1).ToString();
            box.Focus();
            box.SelectAll();
        }

        void ShowHelp(bool visible)
        {
            Show("Help", visible);
            if (visible) Button("HelpClose").Focus();
        }

        void ReadingMode(bool on)
        {
            if (on == reading || (on && pageCount == 0)) return;
            reading = on;
            if (on) beforeReading = Window.WindowState;
            Show("Sidebar", !on && !settings.HideSidebar);
            Show("Header", !on);
            Show("Footer", !on);
            ShowPages();
            // Windows only covers the taskbar if the window maximizes after losing its frame.
            Window.WindowState = WindowState.Normal;
            Window.WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
            Window.ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;
            Window.WindowState = on ? WindowState.Maximized : beforeReading;
            if (on) Toast("Reading mode. Press Esc to leave.");
            else HideToast();
        }

        void RestoreWindow()
        {
            if (settings.Width >= Window.MinWidth && settings.Height >= Window.MinHeight)
            {
                Window.Width = settings.Width;
                Window.Height = settings.Height;
                // A monitor may have been unplugged since last time.
                var title = new Rect(settings.Left + 60, settings.Top, Math.Max(1, settings.Width - 120), 30);
                var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                if (screens.Contains(title))
                {
                    Window.WindowStartupLocation = WindowStartupLocation.Manual;
                    Window.Left = settings.Left;
                    Window.Top = settings.Top;
                }
            }
            if (settings.Maximized) Window.WindowState = WindowState.Maximized;
        }

        void SaveWindow()
        {
            settings.Maximized = (reading ? beforeReading : Window.WindowState) == WindowState.Maximized;
            var bounds = Window.RestoreBounds;
            if (!bounds.IsEmpty)
            {
                settings.Left = bounds.Left;
                settings.Top = bounds.Top;
                settings.Width = bounds.Width;
                settings.Height = bounds.Height;
            }
            settings.Save();
        }

        void Toast(string text, string action = null, Action run = null, bool keep = false)
        {
            Text("ToastText", text);
            toastAction = run;
            Button("ToastAction").Content = action;
            Show("ToastAction", action != null);
            Show("ToastClose", !keep);
            Show("Toast", true);
            toast.Stop();
            if (!keep) toast.Start();
        }

        void HideToast()
        {
            toast.Stop();
            toastAction = null;
            Show("Toast", false);
        }

        static string SafeName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            return name;
        }

        static void Reveal(string path)
        {
            if (path != null) Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        string AskTarget(string name, string filter)
        {
            var dialog = new SaveFileDialog { FileName = SafeName(name), Filter = filter, AddExtension = true };
            return dialog.ShowDialog(Window) == true ? dialog.FileName : null;
        }

        async void ExportPdf()
        {
            if (pageCount == 0 || export != null) return;
            string target = AskTarget(Get<TextBlock>("TitleText").Text, "PDF document|*.pdf");
            if (target != null) await SavePdf(target);
        }

        public async Task SavePdf(string target)
        {
            string source = active, title = Get<TextBlock>("TitleText").Text;
            export = new CancellationTokenSource();
            var cancel = export.Token;
            Action stop = export.Cancel;
            Toast("Exporting…", "Cancel", stop, true);
            var progress = new Progress<Tuple<int, int>>(p => {
                if (export != null && !cancel.IsCancellationRequested)
                    Toast("Exporting page " + p.Item1 + " of " + p.Item2 + "…", "Cancel", stop, true);
            });
            string result;
            bool saved = false;
            try
            {
                string missing = await Task.Run(() => Export.ToPdf(source, title, target,
                    (page, total) => ((IProgress<Tuple<int, int>>)progress).Report(Tuple.Create(page, total)), cancel));
                result = "Saved " + Path.GetFileName(target) + "." + (missing == null ? "" : " Some content is missing. " + missing);
                saved = true;
            }
            catch (OperationCanceledException) { result = "Export cancelled. Nothing was saved."; }
            catch (Exception ex) { result = "Couldn’t export. " + ex.Message; }
            export = null;
            Toast(result, saved ? "Show in folder" : null, saved ? () => Reveal(target) : (Action)null);
        }

        async void ExportPng()
        {
            if (pageCount == 0) return;
            string source = active;
            int page = currentPage;
            string target = AskTarget(Get<TextBlock>("TitleText").Text + " - page " + (page + 1), "PNG image|*.png");
            if (target == null) return;
            try
            {
                string missing = await Studio.Run(() => Export.ToPng(source, page, target));
                Toast("Saved " + Path.GetFileName(target) + "." + (missing == null ? "" : " " + missing), "Show in folder", () => Reveal(target));
            }
            catch (Exception ex) { Toast("Couldn’t save the image. " + ex.Message); }
        }

        async void CopyPage()
        {
            if (pageCount == 0) return;
            string source = active;
            int page = currentPage;
            try
            {
                Clipboard.SetImage(await Studio.Run(() => PageArt.Raster(Export.Load(source, page), 2)));
                Toast("Copied page " + (page + 1) + ".");
            }
            catch (Exception ex) { Toast("Couldn’t copy the page. " + ex.Message); }
        }

        void Print()
        {
            if (pageCount == 0) return;
            var dialog = new PrintDialog { UserPageRangeEnabled = true, MinPage = 1, MaxPage = (uint)pageCount,
                PageRange = new PageRange(1, pageCount) };
            try
            {
                if (dialog.ShowDialog() != true) return;
                int first = 0, count = pageCount;
                if (dialog.PageRangeSelection == PageRangeSelection.UserPages)
                {
                    first = Math.Max(1, Math.Min(dialog.PageRange.PageFrom, dialog.PageRange.PageTo)) - 1;
                    count = Math.Min(pageCount, Math.Max(dialog.PageRange.PageFrom, dialog.PageRange.PageTo)) - first;
                }
                var media = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
                var printable = dialog.PrintQueue.GetPrintCapabilities(dialog.PrintTicket).PageImageableArea;
                var area = printable == null ? new Rect(media) :
                    new Rect(printable.OriginWidth, printable.OriginHeight, printable.ExtentWidth, printable.ExtentHeight);
                dialog.PrintDocument(new NotebookPaginator(active, first, count, media, area), Get<TextBlock>("TitleText").Text);
                Toast("Sent " + count + (count == 1 ? " page" : " pages") + " to the printer.");
            }
            catch (Exception ex) { Toast("Couldn’t print. " + ex.Message); }
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox;
            if (Get<Grid>("Help").IsVisible)
            {
                if (e.Key == Key.Escape || e.Key == Key.F1) { ShowHelp(false); e.Handled = true; }
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.O: ChooseFile(); break;
                    case Key.F: ReadingMode(false); if (settings.HideSidebar) ToggleSidebar(); search.Focus(); search.SelectAll(); break;
                    case Key.B: if (!reading) ToggleSidebar(); break;
                    case Key.T: settings.HidePages = !settings.HidePages; ShowPages(); break;
                    case Key.G: if (!reading) EditPage(true); break;
                    case Key.E: ExportPdf(); break;
                    case Key.P: Print(); break;
                    case Key.C: if (typing) return; CopyPage(); break;
                    case Key.I: SetFit(Fit.Ink); break;
                    case Key.D0: case Key.NumPad0: SetFit(Fit.Page); break;
                    case Key.D1: case Key.NumPad1: Zoom(1 / paper.Scale); break;
                    case Key.D2: case Key.NumPad2: SetFit(Fit.Width); break;
                    case Key.OemPlus: case Key.Add: Zoom(1.25); break;
                    case Key.OemMinus: case Key.Subtract: Zoom(.8); break;
                    default: return;
                }
            }
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                if (e.Key == Key.O) ChooseFolder();
                else if (e.Key == Key.E) ExportPng();
                else return;
            }
            else if (Keyboard.Modifiers != ModifierKeys.None) return;
            else if (e.Key == Key.F1) ShowHelp(true);
            else if (e.Key == Key.F5) Refresh();
            else if (e.Key == Key.F11) ReadingMode(!reading);
            else if (e.Key == Key.Escape && reading) ReadingMode(false);
            else if (e.Key == Key.Escape && search.IsFocused) search.Clear();
            else if (e.Key == Key.PageDown) Move(1);
            else if (e.Key == Key.PageUp) Move(-1);
            else if (e.Key == Key.Home && !typing) GoTo(0);
            else if (e.Key == Key.End && !typing) GoTo(pageCount - 1);
            else return;
            e.Handled = true;
        }
    }
}
