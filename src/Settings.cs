using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace CollaViewer
{
    // Remembers how the app was left. Stored locally, never inside a notebook.
    public sealed class Settings
    {
        public const string FileName = "settings.json";
        string file;
        public string Theme { get; set; }
        public string Fit { get; set; }
        public bool SortByName { get; set; }
        public bool HideSidebar { get; set; }
        public bool HidePages { get; set; }
        public string Root { get; set; }
        public string Note { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
        // Most recent last.
        public List<Place> Places { get; set; }

        public sealed class Place
        {
            public string Path { get; set; }
            public int Page { get; set; }
        }

        public Settings() { Places = new List<Place>(); }

        public static Settings ForUser()
        {
            return Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CollaNoteViewer", FileName));
        }

        public static Settings Load(string path)
        {
            Settings result = null;
            try { if (File.Exists(path)) result = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path)); }
            catch (Exception) { }
            result = result ?? new Settings();
            result.Places = (result.Places ?? new List<Place>()).Where(p => p != null && p.Path != null).ToList();
            result.file = path;
            return result;
        }

        public int PageOf(string note)
        {
            var place = Places.FirstOrDefault(p => p.Path == note);
            return place == null ? 0 : Math.Max(0, place.Page);
        }

        public void Remember(string note, int page)
        {
            Note = note;
            Places.RemoveAll(p => p.Path == note);
            Places.Add(new Place { Path = note, Page = page });
            if (Places.Count > 300) Places.RemoveAt(0);
        }

        public void Save()
        {
            if (file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string temp = file + ".tmp";
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            // Losing a preference is better than interrupting the user.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
