using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using Microsoft.Win32;

namespace CollaViewer
{
    // Gives the downloaded executable a permanent per-user home, a Start entry and
    // an uninstaller. The installed copy is also the launcher for verified updates.
    sealed class Install
    {
        const string AppName = "CollaNote Viewer";
        const string FileName = "CollaNoteViewer.exe";
        readonly string source;
        readonly string home;
        readonly string key;
        public readonly string Target;
        public readonly string Shortcut;

        public Install(string source, string home, string programs, string key)
        {
            this.source = source;
            this.home = home;
            this.key = key;
            Target = Path.Combine(home, FileName);
            Shortcut = Path.Combine(programs, AppName + ".lnk");
        }

        public static Install ForUser()
        {
            return new Install(Assembly.GetExecutingAssembly().Location,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CollaNoteViewer"),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.Create),
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CollaNoteViewer");
        }

        bool Registered
        {
            get { using (var entry = Registry.CurrentUser.OpenSubKey(key)) return entry != null; }
        }

        static Version VersionOf(string exe)
        {
            try { return AssemblyName.GetAssemblyName(exe).Version; }
            catch (Exception) { return new Version(0, 0, 0, 0); }
        }

        // Returns true when this call replaced or created the installed executable.
        public bool Ensure()
        {
            bool isTarget = string.Equals(Path.GetFullPath(source), Path.GetFullPath(Target), StringComparison.OrdinalIgnoreCase);
            var version = VersionOf(source);
            var installed = isTarget ? version : VersionOf(Target);
            bool copy = installed < version;
            if (copy) Replace();
            if (copy || !isTarget || !Registered)
            {
                WriteShortcut();
                Register(copy ? version : installed);
            }
            return copy;
        }

        void Replace()
        {
            Directory.CreateDirectory(home);
            string fresh = Target + ".new", old = Target + ".old";
            // Copy only the contents: the download's web marker would otherwise prompt on every launch.
            File.WriteAllBytes(fresh, File.ReadAllBytes(source));
            // Windows allows a running executable to be renamed, but not overwritten.
            if (File.Exists(old)) File.Delete(old);
            bool moved = File.Exists(Target);
            if (moved) File.Move(Target, old);
            try { File.Move(fresh, Target); }
            catch (Exception)
            {
                if (moved) File.Move(old, Target);
                throw;
            }
            try { File.Delete(old); }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        void WriteShortcut()
        {
            // WScript.Shell cannot save paths outside the system's ANSI code page.
            var link = (IShellLink)new ShellLink();
            try
            {
                link.SetPath(Target);
                link.SetWorkingDirectory(home);
                link.SetDescription("View CollaNote notebooks synced through iCloud");
                link.SetIconLocation(Target, 0);
                ((IPersistFile)link).Save(Shortcut, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        void Register(Version version)
        {
            using (var entry = Registry.CurrentUser.CreateSubKey(key))
            {
                entry.SetValue("DisplayName", AppName);
                entry.SetValue("DisplayVersion", version.ToString(3));
                entry.SetValue("DisplayIcon", Target);
                entry.SetValue("Publisher", "FranciscoPorto-dev");
                entry.SetValue("URLInfoAbout", "https://github.com/FranciscoPorto-dev/collanote-viewer");
                entry.SetValue("InstallLocation", home);
                entry.SetValue("UninstallString", "\"" + Target + "\" --uninstall");
                entry.SetValue("EstimatedSize", (int)(new FileInfo(Target).Length / 1024), RegistryValueKind.DWord);
                entry.SetValue("NoModify", 1, RegistryValueKind.DWord);
                entry.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public void Remove()
        {
            string updates = Path.Combine(home, "Updates");
            if (Directory.Exists(updates)) Directory.Delete(updates, true);
            foreach (string extra in new[] { ".old", ".new" }) File.Delete(Target + extra);
            File.Delete(Path.Combine(home, Settings.FileName));
            if (File.Exists(Target))
            {
                try { File.Delete(Target); }
                catch (UnauthorizedAccessException)
                {
                    // The uninstaller is running from this file, so move it out of the way.
                    File.Move(Target, Path.Combine(Path.GetTempPath(), "CollaNoteViewer-" + Guid.NewGuid().ToString("N") + ".exe"));
                }
            }
            File.Delete(Shortcut);
            if (Directory.Exists(home) && !Directory.EnumerateFileSystemEntries(home).Any()) Directory.Delete(home);
            Registry.CurrentUser.DeleteSubKeyTree(key, false);
        }

        // Returns true when the installed copy has taken over from this process.
        public bool Start(string[] args)
        {
            try
            {
                bool first = !Registered;
                if (!Ensure()) return false;
                if (first) MessageBox.Show("CollaNote Viewer is now installed for your Windows account.\n\n" +
                    "Search for “CollaNote Viewer” in Start to open it. You no longer need the downloaded file.\n\n" +
                    "To remove it, open Settings > Apps > Installed apps.",
                    AppName, MessageBoxButton.OK, MessageBoxImage.Information);
                return Process.Start(new ProcessStartInfo(Target, Updates.Arguments(args)) { UseShellExecute = false }) != null;
            }
            // Viewing notes matters more than installing, for example on a locked-down PC.
            catch (Exception) { return false; }
        }

        public void Uninstall()
        {
            using (var self = Process.GetCurrentProcess())
            if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FileName))
                .Any(p => p.Id != self.Id && p.SessionId == self.SessionId))
            {
                MessageBox.Show("Close CollaNote Viewer, then uninstall it again.", AppName,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try { Remove(); }
            catch (Exception error)
            {
                MessageBox.Show("Couldn’t finish removing CollaNote Viewer.\n\n" + error.Message, AppName,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        // Methods must stay in COM order. The Skip entries are unused slots.
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            void SkipGetPath();
            void SkipGetIDList();
            void SkipSetIDList();
            void SkipGetDescription();
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SkipGetWorkingDirectory();
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void SkipGetArguments();
            void SkipSetArguments();
            void SkipGetHotkey();
            void SkipSetHotkey();
            void SkipGetShowCmd();
            void SkipSetShowCmd();
            void SkipGetIconLocation();
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SkipSetRelativePath();
            void SkipResolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
    }
}
