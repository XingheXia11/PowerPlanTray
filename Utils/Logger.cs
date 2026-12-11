using System;
using System.IO;
using System.Text;

namespace PowerHUB.Utils
{
    internal static class Logger
    {
        private static readonly object Sync = new object();
        private static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerHUB");
        private static readonly string FilePath = Path.Combine(DirectoryPath, "PowerHUB.log");
        private static bool debugEnabled;

        public static bool DebugEnabled
        {
            get { return debugEnabled; }
            set { debugEnabled = value; }
        }

        public static string LogFilePath { get { return FilePath; } }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Warn(string message)
        {
            Write("WARN", message);
        }

        public static void Error(string message)
        {
            Write("ERROR", message);
        }

        public static void Debug(string message)
        {
            if (debugEnabled) Write("DEBUG", message);
        }

        private static void Write(string level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(DirectoryPath);
                    if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 1024 * 1024)
                    {
                        string old = FilePath + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    StringBuilder line = new StringBuilder();
                    line.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                    line.Append(" [").Append(level).Append("] ").Append(message).Append('\n');
                    File.AppendAllText(FilePath, line.ToString(), Encoding.UTF8);
                }
            }
            catch
            {
                // 日志失败不能影响托盘程序。
            }
        }
    }
}
