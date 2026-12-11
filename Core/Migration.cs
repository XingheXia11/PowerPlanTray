using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using PowerHUB.Utils;

namespace PowerHUB.Core
{
    internal static class Migration
    {
        // 旧版 PowerPlanTray.exe 与 PowerHUB.exe 同目录时不允许同时常驻。
        // 先尝试优雅关闭，2 秒后仍存活才强杀；只处理同目录实例，避免误伤其它安装位置。
        public static void HandleLegacyProcess()
        {
            try
            {
                string legacyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PowerPlanTray.exe");
                if (!File.Exists(legacyPath)) return;
                Process[] processes = Process.GetProcessesByName("PowerPlanTray");
                foreach (Process process in processes)
                {
                    try
                    {
                        string path;
                        try { path = process.MainModule != null ? process.MainModule.FileName : ""; }
                        catch { path = ""; }
                        if (!string.Equals(path, legacyPath, StringComparison.OrdinalIgnoreCase)) continue;

                        Logger.Info("检测到旧版 PowerPlanTray 进程，开始迁移关闭");
                        bool closed = false;
                        try { closed = process.CloseMainWindow(); } catch { closed = false; }
                        if (!closed || !process.WaitForExit(2000))
                        {
                            try { process.Kill(); process.WaitForExit(2000); } catch { }
                        }
                        Logger.Info("旧版 PowerPlanTray 进程已退出");
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("旧版进程迁移失败：" + ex.Message);
            }
        }
    }
}
