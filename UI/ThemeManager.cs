using System;
using System.Drawing;
using Microsoft.Win32;

namespace PowerHUB.UI
{
    internal static class ThemeManager
    {
        static ThemeManager()
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += delegate(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
            {
                if (e.Category == Microsoft.Win32.UserPreferenceCategory.General) Refresh();
            };
        }

        private static bool isDark;
        private static string mode = "System";

        public static event EventHandler Changed;

        public static bool IsDark { get { return isDark; } }
        public static string Mode { get { return mode; } }

        public static string ModeText()
        {
            if (string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)) return "浅色";
            if (string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)) return "深色";
            return "跟随系统";
        }

        public static void Apply(string themeMode)
        {
            mode = string.Equals(themeMode, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" :
                   string.Equals(themeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "System";
            Refresh();
        }

        public static void Refresh()
        {
            bool newValue;
            if (string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)) newValue = true;
            else if (string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)) newValue = false;
            else newValue = ReadWindowsTheme();
            bool changed = newValue != isDark;
            isDark = newValue;
            if (changed && Changed != null) Changed(null, EventArgs.Empty);
        }

        private static bool ReadWindowsTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key == null) return false;
                    object value = key.GetValue("AppsUseLightTheme");
                    return value == null || (int)value == 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class UiColors
    {
        public static Color Background { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(24, 27, 33) : System.Drawing.Color.FromArgb(241, 243, 248); } }
        public static Color Card { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(38, 42, 51) : System.Drawing.Color.White; } }
        public static Color CardBorder { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(52, 58, 70) : System.Drawing.Color.FromArgb(226, 230, 238); } }
        public static Color Track { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(56, 62, 74) : System.Drawing.Color.FromArgb(232, 236, 242); } }
        public static Color IconInk { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(168, 178, 194) : System.Drawing.Color.FromArgb(88, 102, 124); } }
        public static Color TextMain { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(240, 243, 248) : System.Drawing.Color.FromArgb(28, 36, 48); } }
        public static Color TextSub { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(146, 156, 174) : System.Drawing.Color.FromArgb(110, 122, 140); } }
        public static Color Line { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(61, 67, 81) : System.Drawing.Color.FromArgb(226, 230, 237); } }
        public static Color Hover { get { return ThemeManager.IsDark ? System.Drawing.Color.FromArgb(50, 56, 69) : System.Drawing.Color.FromArgb(244, 246, 251); } }
        public static Color Brand { get { return System.Drawing.Color.FromArgb(52, 120, 229); } }
        public static Color Low { get { return System.Drawing.Color.FromArgb(255, 59, 48); } }
        public static Color Charging { get { return System.Drawing.Color.FromArgb(0, 122, 255); } }
        public static Color Normal { get { return System.Drawing.Color.FromArgb(52, 199, 89); } }
        public static Color Warning { get { return System.Drawing.Color.FromArgb(230, 145, 40); } }
    }
}
