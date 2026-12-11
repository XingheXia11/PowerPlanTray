using System;
using System.IO;
using PowerHUB.Utils;

namespace PowerHUB.Core
{
    public sealed class AppConfig
    {
        public bool StartWithWindows = true;
        public string Theme = "System";
        public string Language = "zh-CN";
        public bool EnablePowerPlan = true;
        public bool DeviceBatteryEnabled = true;
        public int RefreshInterval = 20;
        public bool ShowDisconnected = true;
        public bool KeepLastReading = true;
        public bool StandardHidBattery;
        public bool LowBatteryAlert = true;
        public int LowBatteryThreshold = 20;
        public bool ShowDeviceBattery = true;
        public bool ShowPowerPlan = true;
        public bool DebugLog;
        public int PowerRefreshMs = 3000;
        public string[] WeakWords = { "电影", "办公", "节能", "省电", "低热", "低耗", "低功耗" };
        public string[] MidWords = { "AI", "平衡" };
        public string[] StrongWords = { "游戏", "卓越", "高性能", "极致" };

        public string ConfigPath { get; private set; }
        public string LegacyConfigPath { get; private set; }
        public bool MigratedFromLegacy { get; private set; }

        public static AppConfig Load()
        {
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            AppConfig config = new AppConfig();
            config.ConfigPath = Path.Combine(directory, "PowerHUB.ini");
            config.LegacyConfigPath = Path.Combine(directory, "PowerPlanTray.ini");

            IniHelper current = IniHelper.Load(config.ConfigPath);
            IniHelper legacy = IniHelper.Load(config.LegacyConfigPath);
            bool newExists = File.Exists(config.ConfigPath);
            bool legacyExists = File.Exists(config.LegacyConfigPath);
            config.MigratedFromLegacy = !newExists && legacyExists;

            config.StartWithWindows = ReadBool(current, legacy, "General", "StartWithWindows", "", true);
            config.Theme = ReadString(current, legacy, "General", "Theme", "", "System");
            config.Language = ReadString(current, legacy, "General", "Language", "", "zh-CN");
            config.EnablePowerPlan = ReadBool(current, legacy, "Power", "EnablePowerPlan", "", true);
            config.ShowPowerPlan = ReadBool(current, legacy, "UI", "ShowPowerPlan", "", true);
            config.ShowDeviceBattery = ReadBool(current, legacy, "UI", "ShowDeviceBattery", "显示外设电量", true);
            config.DeviceBatteryEnabled = ReadBool(current, legacy, "DeviceBattery", "Enabled", "显示外设电量", true);
            config.RefreshInterval = ReadInt(current, legacy, "DeviceBattery", "RefreshInterval", "外设电量刷新秒", 20, 5, 3600);
            config.ShowDisconnected = ReadBool(current, legacy, "DeviceBattery", "ShowDisconnected", "", true);
            config.KeepLastReading = ReadBool(current, legacy, "DeviceBattery", "KeepLastReading", "", true);
            config.StandardHidBattery = ReadBool(current, legacy, "DeviceBattery", "StandardHidBattery", "", false);
            config.LowBatteryAlert = ReadBool(current, legacy, "DeviceBattery", "LowBatteryAlert", "", true);
            config.LowBatteryThreshold = ReadInt(current, legacy, "DeviceBattery", "LowBatteryThreshold", "", 20, 5, 50);
            config.DebugLog = ReadBool(current, legacy, "General", "DebugLog", "", false);
            config.PowerRefreshMs = ReadInt(current, legacy, "Power", "RefreshIntervalMs", "刷新间隔毫秒", 3000, 1000, 60000);

            config.WeakWords = ReadWords(current, legacy, "Power", "WeakWords", "弱档关键词", config.WeakWords);
            config.MidWords = ReadWords(current, legacy, "Power", "MidWords", "中档关键词", config.MidWords);
            config.StrongWords = ReadWords(current, legacy, "Power", "StrongWords", "强档关键词", config.StrongWords);

            if (!string.Equals(config.Theme, "Light", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(config.Theme, "Dark", StringComparison.OrdinalIgnoreCase))
            {
                config.Theme = "System";
            }

            if (config.MigratedFromLegacy)
            {
                try { config.Save(); } catch { }
            }
            return config;
        }

        public void Save()
        {
            IniHelper ini = new IniHelper();
            ini.Set("General", "StartWithWindows", StartWithWindows ? "1" : "0");
            ini.Set("General", "Theme", Theme);
            ini.Set("General", "Language", Language);
            ini.Set("General", "DebugLog", DebugLog ? "1" : "0");
            ini.Set("Power", "EnablePowerPlan", EnablePowerPlan ? "1" : "0");
            ini.Set("Power", "RefreshIntervalMs", PowerRefreshMs.ToString());
            ini.Set("Power", "WeakWords", string.Join(",", WeakWords));
            ini.Set("Power", "MidWords", string.Join(",", MidWords));
            ini.Set("Power", "StrongWords", string.Join(",", StrongWords));
            ini.Set("DeviceBattery", "Enabled", DeviceBatteryEnabled ? "1" : "0");
            ini.Set("DeviceBattery", "RefreshInterval", RefreshInterval.ToString());
            ini.Set("DeviceBattery", "ShowDisconnected", ShowDisconnected ? "1" : "0");
            ini.Set("DeviceBattery", "KeepLastReading", KeepLastReading ? "1" : "0");
            ini.Set("DeviceBattery", "StandardHidBattery", StandardHidBattery ? "1" : "0");
            ini.Set("DeviceBattery", "LowBatteryAlert", LowBatteryAlert ? "1" : "0");
            ini.Set("DeviceBattery", "LowBatteryThreshold", LowBatteryThreshold.ToString());
            ini.Set("UI", "ShowDeviceBattery", ShowDeviceBattery ? "1" : "0");
            ini.Set("UI", "ShowPowerPlan", ShowPowerPlan ? "1" : "0");
            ini.Save(ConfigPath);
        }

        private static bool ReadBool(IniHelper current, IniHelper legacy, string section, string key, string legacyKey, bool fallback)
        {
            string value = current.Get(section, key, null);
            if (string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(legacyKey)) value = legacy.Get("", legacyKey, null);
            if (string.IsNullOrEmpty(value)) return fallback;
            value = value.Trim();
            return !(value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                     value.Equals("no", StringComparison.OrdinalIgnoreCase) || value == "否");
        }

        private static int ReadInt(IniHelper current, IniHelper legacy, string section, string key, string legacyKey, int fallback, int min, int max)
        {
            string value = current.Get(section, key, null);
            if (string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(legacyKey)) value = legacy.Get("", legacyKey, null);
            int parsed;
            if (!int.TryParse(value, out parsed)) return fallback;
            if (parsed < min) return min;
            if (parsed > max) return max;
            return parsed;
        }

        private static string ReadString(IniHelper current, IniHelper legacy, string section, string key, string legacyKey, string fallback)
        {
            string value = current.Get(section, key, null);
            if (string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(legacyKey)) value = legacy.Get("", legacyKey, null);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        private static string[] ReadWords(IniHelper current, IniHelper legacy, string section, string key, string legacyKey, string[] fallback)
        {
            string value = current.Get(section, key, null);
            if (string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(legacyKey)) value = legacy.Get("", legacyKey, null);
            if (string.IsNullOrEmpty(value)) return fallback;
            string[] parts = value.Split(new char[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return fallback;
            for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            return parts;
        }
    }
}
