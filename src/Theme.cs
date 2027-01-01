using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace CollaViewer
{
    // Paper stays white in both themes, so ink keeps the colors chosen on the iPad.
    static class Theme
    {
        static readonly string[,] colors = {
            //  key            light        dark
            { "Surface",      "#FFFFFF",   "#1B2027" },
            { "Panel",        "#FAFBFD",   "#15191F" },
            { "Canvas",       "#E9EDF3",   "#0F1216" },
            { "Body",         "#172640",   "#E6EAF0" },
            { "Soft",         "#354862",   "#C3CCD8" },
            { "Muted",        "#586A82",   "#9AA6B6" },
            { "Rule",         "#E0E5EC",   "#2B323C" },
            { "Blue",         "#1463CE",   "#7AB0FF" },
            { "Action",       "#1463CE",   "#2B69CC" },
            { "Hover",        "#EFF2F7",   "#232A33" },
            { "Selected",     "#E2EEFF",   "#1F3557" },
            { "SelectedText", "#1156B4",   "#B4D2FF" },
            { "Field",        "#FFFFFF",   "#1F252D" },
            { "FieldRule",    "#D9DFE9",   "#3A4450" },
            { "Subtle",       "#EBEFF5",   "#262D37" },
            { "Wash",         "#120D3468", "#16FFFFFF" },
            { "WashPressed",  "#260D3468", "#2BFFFFFF" },
            { "WarnBack",     "#FFF4D6",   "#3D3013" },
            { "WarnText",     "#834910",   "#F4CF83" },
            { "FolderFill",   "#C9E2FF",   "#25436E" },
            { "Bar",          "#B4BECB",   "#46515E" },
            { "BarHover",     "#8895A6",   "#647181" },
            { "Good",         "#16845E",   "#3FBF8F" },
            { "Busy",         "#C2620A",   "#F0A04B" },
            { "Scrim",        "#730F1A2B", "#99000000" }
        };

        public static bool SystemDark()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return key != null && Equals(key.GetValue("AppsUseLightTheme"), 0);
        }

        public static bool IsDark(string choice)
        {
            return choice == "Dark" || (choice != "Light" && SystemDark());
        }

        public static void Apply(Window window, bool dark)
        {
            for (int i = 0; i < colors.GetLength(0); i++)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i, dark ? 2 : 1]));
                brush.Freeze();
                window.Resources[colors[i, 0]] = brush;
            }
            // Menus and tooltips open outside the window, so they look resources up here.
            if (Application.Current != null && !Application.Current.Resources.MergedDictionaries.Contains(window.Resources))
            {
                Application.Current.Resources.MergedDictionaries.Clear();
                Application.Current.Resources.MergedDictionaries.Add(window.Resources);
            }
            TitleBar(window, dark);
        }

        public static void TitleBar(Window window, bool dark)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            try { DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)); }
            catch (DllNotFoundException) { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
