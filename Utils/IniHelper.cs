using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PowerHUB.Utils
{
    internal sealed class IniHelper
    {
        private readonly Dictionary<string, Dictionary<string, string>> sections =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public static IniHelper Load(string path)
        {
            IniHelper ini = new IniHelper();
            if (!File.Exists(path)) return ini;
            try
            {
                string section = "";
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                    if (line.Length >= 2 && line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        section = line.Substring(1, line.Length - 2).Trim();
                        ini.GetSection(section);
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string value = line.Substring(eq + 1).Trim();
                    ini.GetSection(section)[key] = value;
                }
            }
            catch
            {
                // 配置损坏时采用默认值。
            }
            return ini;
        }

        public Dictionary<string, string> GetSection(string section)
        {
            Dictionary<string, string> values;
            if (!sections.TryGetValue(section, out values))
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sections[section] = values;
            }
            return values;
        }

        public string Get(string section, string key, string fallback)
        {
            string value;
            return GetSection(section).TryGetValue(key, out value) ? value : fallback;
        }

        public void Set(string section, string key, string value)
        {
            GetSection(section)[key] = value ?? "";
        }

        public void Save(string path)
        {
            StringBuilder builder = new StringBuilder();
            foreach (KeyValuePair<string, Dictionary<string, string>> section in sections)
            {
                if (builder.Length > 0) builder.AppendLine();
                builder.Append('[').Append(section.Key).AppendLine("]");
                foreach (KeyValuePair<string, string> item in section.Value)
                {
                    builder.Append(item.Key).Append('=').Append(item.Value).AppendLine();
                }
            }
            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
        }
    }
}
