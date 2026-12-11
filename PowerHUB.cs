// PowerHUB —— Windows 托盘电源计划与外设电量中心
// 右键点击托盘图标弹出快速菜单；双击图标直达 Windows 电源选项。
// 直接调用 powrprof.dll（PowerEnumerate / PowerGetActiveScheme / PowerSetActiveScheme），
// 不依赖 powercfg.exe，不会闪黑窗。
// 编译：双击运行 build.cmd（使用 Windows 自带的 .NET Framework csc.exe）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using PowerHUB.Core;
using PowerHUB.UI;
using PowerHUB.Utils;

[assembly: AssemblyTitle("PowerHUB")]
[assembly: AssemblyDescription("Windows System & Device Hub")]
[assembly: AssemblyProduct("PowerHUB")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

namespace PowerHUB
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // 隐藏参数：导出三档图标 PNG（256px，README 素材/预览用）后退出
            string[] args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && string.Equals(args[1], "/export-icons", StringComparison.OrdinalIgnoreCase))
            {
                TrayContext.ExportIcons(Application.StartupPath);
                return;
            }

#if POWERHUB_PREVIEW
            if (args.Length > 2 && string.Equals(args[1], "/preview", StringComparison.OrdinalIgnoreCase))
            {
                Application.EnableVisualStyles();
                AppConfig previewConfig = AppConfig.Load();
                ThemeManager.Apply(args.Length > 3 ? args[3] : previewConfig.Theme);
                TrayContext context = new TrayContext(previewConfig);
                context.PreviewToFile(args[2], args.Length > 4 ? args[4] : "");
                return;
            }
#endif

            AppConfig config = AppConfig.Load();
            Logger.DebugEnabled = config.DebugLog;
            ThemeManager.Apply(config.Theme);
            Migration.HandleLegacyProcess();

            bool createdNew;
            using (System.Threading.Mutex mutex = new System.Threading.Mutex(true, @"Local\PowerHUB.SingleInstance", out createdNew))
            {
                if (!createdNew) return; // 已有实例在运行
                Application.EnableVisualStyles();
                try
                {
                    Application.Run(new TrayContext(config));
                }
                catch (Exception ex)
                {
                    Logger.Error("主循环异常：" + ex.GetType().Name + " " + ex.Message);
                    MessageBox.Show("PowerHUB 发生错误，即将退出。\n\n" + ex.GetType().Name + ": " + ex.Message,
                        "PowerHUB", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "PowerHUB";
        private const string LegacyRunValueName = "PowerPlanTray";
        private const string AppKeyPath = @"Software\PowerHUB";
        private const string LegacyAppKeyPath = @"Software\PowerPlanTray";
        private const string WelcomeValueName = "WelcomeShown";
        private const uint AccessScheme = 16; // powrprof.h: ACCESS_SCHEME
        private const uint ERROR_NO_MORE_ITEMS = 259; // PowerEnumerate 正常枚举结束

        private readonly OwnerForm ownerForm;
        private readonly IntPtr ownerHandle;
        private readonly NotifyIcon tray;
        private readonly Timer refreshTimer;
        private TrayPopupForm popupForm;
        private Icon currentIcon;
        private readonly AppConfig cfg;
        private string lastSignature = "";
        private string popupSignature = "";
        private bool popupAutoRun;
        private int switching;
        private bool menuOpen;
        private List<PlanInfo> lastPlans = new List<PlanInfo>();
        private DeviceManager deviceManager;
        private List<BatteryReading> batteryReadings = new List<BatteryReading>();
        private uint lastPlanError;      // 最近一次 GetPlans 遇到的真实 API 错误码（0 = 无）
        private uint reportedPlanError;  // 已提示过的错误码，避免重复弹窗

        [DllImport("powrprof.dll")]
        private static extern uint PowerEnumerate(IntPtr RootPowerKey, IntPtr SchemeGuid, IntPtr SubGroupOfPowerSettingsGuid, uint AccessFlags, uint Index, byte[] Buffer, ref uint BufferSize);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadFriendlyName(IntPtr RootPowerKey, ref Guid SchemeGuid, IntPtr SubGroupOfPowerSettings, IntPtr PowerSettingGuid, byte[] Buffer, ref uint BufferSize);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string message);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point p);

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        public TrayContext(AppConfig config)
        {
            // 隐藏窗体：接收 TaskbarCreated 广播，资源管理器重启后自动补回托盘图标。
            cfg = config;
            ownerForm = new OwnerForm(OnTaskbarCreated);
            ownerHandle = ownerForm.Handle;

            List<PlanInfo> plans = GetPlans();
            lastSignature = Signature(plans);
            // 不使用系统默认 ContextMenuStrip；使用自绘悬浮菜单。
            tray = new NotifyIcon
            {
                Text = ComposeTooltip(plans),
                Visible = true
            };
            ApplyIconForActive(plans);
            tray.MouseClick += OnTrayClick;
            tray.MouseDoubleClick += OnTrayDoubleClick;
            ReportPlanError();

            // 定期检查电源计划是否有外部变化（比如在控制面板里改了）
            refreshTimer = new Timer { Interval = cfg.PowerRefreshMs };
            refreshTimer.Tick += delegate { RefreshIfChanged(); };
            refreshTimer.Start();

            FixAutoRunPath();
            MigrateLegacyAutoRun();
            StartDeviceMonitor();
            ThemeManager.Changed += OnThemeChanged;

            // 启动时预热弹出菜单的静态资源（Poppins 字体注册与 Font 对象），避免首次打开菜单才加载
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(TrayPopupForm).TypeHandle);

            // 欢迎气球仅首次运行弹一次（注册表标记），之后启动保持安静
            if (ShouldShowWelcome())
            {
                tray.BalloonTipTitle = "PowerHUB 已在托盘运行";
                tray.BalloonTipText = "右键点击托盘图标打开快速菜单；双击打开 Windows 电源选项。";
                tray.ShowBalloonTip(3000);
            }
        }

        private void OnTaskbarCreated()
        {
            try { tray.Visible = false; tray.Visible = true; } catch { }
        }

        private void OnTrayClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return; // 仅右键唤出面板
            TogglePopupMenu();
        }

        // 只显示托盘悬浮菜单，不显示独立主窗口。
        private void TogglePopupMenu()
        {
            try
            {
                if (popupForm != null && !popupForm.IsDisposed && popupForm.Visible)
                {
                    HidePopup();
                    return;
                }

                // 后台切换进行中：电源 API 会系统级阻塞，改用缓存列表保证菜单秒开
                List<PlanInfo> plans = switching == 1 ? lastPlans : GetPlans();
                if (popupForm == null || popupForm.IsDisposed)
                {
                    popupForm = new TrayPopupForm(this, plans, SafeIsAutoRun(), batteryReadings);
                    popupSignature = Signature(plans);
                    popupAutoRun = SafeIsAutoRun();
                    popupForm.Deactivate += delegate
                    {
                        if (popupForm == null || popupForm.IsDisposed || !popupForm.Visible) return;
                        // 点击任务栏/托盘引起的失焦不自动收起，交给托盘右键显式切换
                        if (CursorOverTaskbar()) return;
                        HidePopup();
                    };
                }
                else
                {
                    SyncPopup(plans, false); // 签名没变就跳过全量重建
                }

                PositionPopup(popupForm);
                menuOpen = true;
                popupForm.Show(ownerForm);
                popupForm.StartFadeIn();
                popupForm.Activate();
                SetForegroundWindow(popupForm.Handle);
            }
            catch (Exception ex)
            {
                tray.BalloonTipTitle = "无法打开快速菜单";
                tray.BalloonTipText = ex.Message;
                tray.ShowBalloonTip(2500);
            }
        }

        private static void PositionPopup(Form form)
        {
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            int x = Cursor.Position.X - form.Width + S(18);
            int y = Cursor.Position.Y - form.Height - S(8);
            if (y < area.Top) y = Cursor.Position.Y + S(8);
            if (x < area.Left) x = area.Left;
            if (x + form.Width > area.Right) x = area.Right - form.Width;
            if (y < area.Top) y = area.Top;
            if (y + form.Height > area.Bottom) y = area.Bottom - form.Height;
            form.Location = new Point(x, y);
        }

        private void HidePopup()
        {
            if (popupForm != null && !popupForm.IsDisposed) popupForm.Hide();
            menuOpen = false;
        }

        // 桌面工作区之外即任务栏，托盘溢出面板单独按窗口类名识别
        private static bool CursorOverTaskbar()
        {
            try
            {
                Point p = Cursor.Position;
                if (!Screen.FromPoint(p).WorkingArea.Contains(p)) return true;

                IntPtr h = WindowFromPoint(p);
                for (int i = 0; i < 8 && h != IntPtr.Zero; i++)
                {
                    StringBuilder sb = new StringBuilder(128);
                    if (GetClassName(h, sb, sb.Capacity) > 0)
                    {
                        string cls = sb.ToString();
                        if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                            cls.IndexOf("Overflow", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                    h = GetParent(h);
                }
                return false;
            }
            catch { return false; }
        }

        private void ClosePopupMenu()
        {
            menuOpen = false;
            TrayPopupForm old = popupForm;
            popupForm = null;
            if (old != null && !old.IsDisposed)
            {
                try { old.Hide(); old.Dispose(); } catch { }
            }
        }

        private bool SafeIsAutoRun()
        {
            try { return IsAutoRun(); }
            catch { return false; }
        }

        // 双击直达 Windows 电源选项；先收起托盘悬浮菜单
        private void OnTrayDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ClosePopupMenu();
            OpenPowerOptions();
        }

        private static void OpenPowerOptions()
        {
            try { Process.Start("control.exe", "/name Microsoft.PowerOptions"); }
            catch { }
        }

        // 欢迎气球只弹一次：HKCU\Software\PowerPlanTray\WelcomeShown 存在即不再弹；删该值可恢复
        private static bool ShouldShowWelcome()
        {
            try
            {
                using (RegistryKey legacy = Registry.CurrentUser.OpenSubKey(LegacyAppKeyPath, false))
                {
                    if (legacy != null && legacy.GetValue(WelcomeValueName) != null)
                    {
                        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AppKeyPath))
                            if (key != null && key.GetValue(WelcomeValueName) == null) key.SetValue(WelcomeValueName, 1, RegistryValueKind.DWord);
                        return false;
                    }
                }
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(AppKeyPath))
                {
                    if (key == null || key.GetValue(WelcomeValueName) != null) return false;
                    key.SetValue(WelcomeValueName, 1, RegistryValueKind.DWord);
                    return true;
                }
            }
            catch { return false; }
        }

        // PowerSetActiveScheme 实测单次约 1~2 秒，必须离开 UI 线程，否则切换期间托盘与菜单整体冻结
        private void ActivatePlan(Guid guid)
        {
            if (System.Threading.Interlocked.CompareExchange(ref switching, 1, 0) != 0) return; // 前一次切换未完成，忽略连点
            try { tray.Text = "电源计划：正在切换…"; } catch { }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Guid g = guid;
                uint err = PowerSetActiveScheme(IntPtr.Zero, ref g);
                try { ownerForm.BeginInvoke(new Action<uint>(FinishActivate), err); }
                catch { System.Threading.Interlocked.Exchange(ref switching, 0); } // 窗口已销毁（退出中）
            });
        }

        private void FinishActivate(uint err)
        {
            System.Threading.Interlocked.Exchange(ref switching, 0);
            if (err != 0)
            {
                tray.BalloonTipTitle = "切换失败";
                tray.BalloonTipText = "PowerSetActiveScheme 返回错误码 " + err;
                tray.ShowBalloonTip(2500);
                return;
            }
            List<PlanInfo> plans = GetPlans();
            ReportPlanError();
            lastSignature = Signature(plans);
            ApplyIconForActive(plans);
            tray.Text = ComposeTooltip(plans);
            if (popupForm != null && !popupForm.IsDisposed && popupForm.Visible)
                SyncPopup(plans, false);
        }

        // 数据或自启动状态没变时不重建控件；隐藏期间不刷新，下次打开按签名补刷
        private void SyncPopup(List<PlanInfo> plans, bool force)
        {
            if (popupForm == null || popupForm.IsDisposed) return;
            string sig = Signature(plans);
            bool autoRun = SafeIsAutoRun();
            if (force || sig != popupSignature || autoRun != popupAutoRun)
            {
                popupForm.RefreshData(plans, autoRun, batteryReadings);
                popupSignature = sig;
                popupAutoRun = autoRun;
            }
        }

        private void ForceRefresh()
        {
            if (switching == 1) return; // 切换中电源 API 会阻塞，跳过手动刷新
            if (deviceManager != null) deviceManager.RequestRefresh();
            try
            {
                List<PlanInfo> plans = GetPlans();
                ReportPlanError();
                lastSignature = Signature(plans);
                ApplyIconForActive(plans);
                tray.Text = ComposeTooltip(plans);
                SyncPopup(plans, true);
            }
            catch (Exception ex)
            {
                tray.BalloonTipTitle = "刷新失败";
                tray.BalloonTipText = ex.Message;
                tray.ShowBalloonTip(2000);
            }
        }

        private void RefreshIfChanged()
        {
            try
            {
                if (menuOpen || switching == 1) return; // 切换中轮询会被电源 API 阻塞，跳过本轮
                List<PlanInfo> plans = GetPlans();
                ReportPlanError();
                string sig = Signature(plans);
                if (sig == lastSignature) return;
                lastSignature = sig;
                ApplyIconForActive(plans);
                tray.Text = ComposeTooltip(plans);
                if (popupForm != null && !popupForm.IsDisposed && popupForm.Visible)
                    SyncPopup(plans, false);
            }
            catch { }
        }

        // 电源 API 真正报错时给出一次适度提示（同一错误码只弹一次）
        private void ReportPlanError()
        {
            if (lastPlanError == 0 || lastPlanError == reportedPlanError) return;
            reportedPlanError = lastPlanError;
            try
            {
                tray.BalloonTipTitle = "读取电源计划出错";
                tray.BalloonTipText = "PowerEnumerate 返回错误码 " + lastPlanError + "，计划列表可能不完整。";
                tray.ShowBalloonTip(3000);
            }
            catch { }
        }

        private void OnThemeChanged(object sender, EventArgs e)
        {
            try { ownerForm.BeginInvoke(new Action(ApplyThemeChanges)); } catch { }
        }

        private void ApplyThemeChanges()
        {
            try
            {
                if (popupForm != null && !popupForm.IsDisposed)
                {
                    popupForm.BackColor = UiColors.Background;
                    SyncPopup(lastPlans, true);
                }
            }
            catch { }
        }

        private void CycleTheme()
        {
            string next = ThemeManager.Mode == "System" ? "Light" :
                          ThemeManager.Mode == "Light" ? "Dark" : "System";
            SetTheme(next);
        }

        private void SetTheme(string mode)
        {
            cfg.Theme = mode;
            SaveConfig();
            ThemeManager.Apply(mode);
            ApplyThemeChanges();
            Logger.Info("主题已切换为 " + mode);
        }

        private void SaveConfig()
        {
            try { cfg.Save(); }
            catch (Exception ex) { Logger.Error("配置保存失败：" + ex.Message); }
        }

        private void RestartDeviceMonitor()
        {
            try { if (deviceManager != null) deviceManager.Dispose(); } catch { }
            deviceManager = null;
            if (!cfg.DeviceBatteryEnabled)
            {
                batteryReadings = new List<BatteryReading>();
                if (popupForm != null && !popupForm.IsDisposed && popupForm.Visible)
                    popupForm.UpdateDeviceReadings(batteryReadings);
                return;
            }
            StartDeviceMonitor();
            try { if (deviceManager != null) deviceManager.RequestRefresh(); } catch { }
        }

        private void ExitApp()
        {
            try { ThemeManager.Changed -= OnThemeChanged; } catch { }
            try { if (deviceManager != null) deviceManager.Dispose(); } catch { }
            try { refreshTimer.Stop(); } catch { }
            try { ClosePopupMenu(); } catch { }
            try { tray.Visible = false; tray.Dispose(); } catch { }
            if (currentIcon != null) { currentIcon.Dispose(); currentIcon = null; }
            try { ownerForm.Close(); } catch { }
            Application.Exit();
        }

        private static string Signature(List<PlanInfo> plans)
        {
            var sb = new StringBuilder();
            foreach (PlanInfo p in plans)
                sb.Append(p.Guid.ToString("D")).Append('|').Append(p.IsActive ? '1' : '0').Append('|').Append(p.Name).Append('\n');
            return sb.ToString();
        }

        // 托盘提示：电源计划 + 外设电量（NotifyIcon.Text 上限 63 字符，放不下就按顺序截断）
        private string ComposeTooltip(List<PlanInfo> plans)
        {
            PlanInfo active = null;
            foreach (PlanInfo p in plans) { if (p.IsActive) { active = p; break; } }
            StringBuilder sb = new StringBuilder("电源计划：");
            sb.Append(active != null ? active.Name : "未知");
            foreach (BatteryReading r in batteryReadings)
            {
                if (!r.BatteryPercent.HasValue) continue;
                string label = r.DeviceType == DeviceKind.Mouse ? "鼠标" : r.DeviceType == DeviceKind.Headset ? "耳机" :
                               r.DeviceType == DeviceKind.Keyboard ? "键盘" : "外设";
                string suffix = r.Status == DeviceStatus.Charging ? "充电" :
                                r.Status == DeviceStatus.Asleep ? "休眠" :
                                r.Status == DeviceStatus.Full ? "满电" : "";
                string piece = " · " + label + " " + r.BatteryPercent.Value + "%" + suffix;
                if (sb.Length + piece.Length > 63) break;
                sb.Append(piece);
            }
            string text = sb.ToString();
            return text.Length <= 63 ? text : text.Substring(0, 63);
        }

        // ---- 外设电量（迈从鼠标 / ATK 耳机） ----

        private void StartDeviceMonitor()
        {
            if (!cfg.DeviceBatteryEnabled) return;
            deviceManager = new DeviceManager(cfg.RefreshInterval, cfg.KeepLastReading, cfg.ShowDisconnected, cfg.StandardHidBattery);
            deviceManager.LowBatteryAlert = cfg.LowBatteryAlert;
            deviceManager.LowBatteryThreshold = cfg.LowBatteryThreshold;
            deviceManager.Updated += delegate { PostBatteryUpdate(); };
            deviceManager.LowBatteryDetected += OnLowBatteryDetected;
            deviceManager.Start();
        }

        private void OnLowBatteryDetected(object sender, LowBatteryEventArgs e)
        {
            try { ownerForm.BeginInvoke(new Action(delegate { ShowLowBatteryBalloon(e.Reading); })); }
            catch { } // 退出过程中窗口已销毁
        }

        private void ShowLowBatteryBalloon(BatteryReading reading)
        {
            try
            {
                tray.BalloonTipIcon = ToolTipIcon.Warning;
                tray.BalloonTipTitle = "外设电量偏低";
                tray.BalloonTipText = reading.DeviceName + " 仅剩 " + reading.BatteryPercent.Value + "%，请及时充电。";
                tray.ShowBalloonTip(4000);
                Logger.Info("低电量提醒：" + reading.DeviceName + " " + reading.BatteryPercent.Value + "%");
            }
            catch { }
        }

        private void PostBatteryUpdate()
        {
            try { ownerForm.BeginInvoke(new Action(OnBatteriesUpdated)); }
            catch { } // 退出过程中窗口已销毁
        }

        private void OnBatteriesUpdated()
        {
            if (deviceManager == null) return;
            batteryReadings = deviceManager.Snapshot();
            try { tray.Text = ComposeTooltip(lastPlans); } catch { }
            if (popupForm != null && !popupForm.IsDisposed && popupForm.Visible)
                popupForm.UpdateDeviceReadings(batteryReadings);
        }

        // ---- 电源计划 API ----

        private List<PlanInfo> GetPlans()
        {
            lastPlanError = 0;
            var plans = new List<PlanInfo>();
            for (uint index = 0; ; index++)
            {
                uint size = 16;
                byte[] buf = new byte[16];
                uint err = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buf, ref size);
                if (err == ERROR_NO_MORE_ITEMS) break; // 正常枚举结束
                if (err != 0)
                {
                    // 真正的 API 错误：记录，不假装列表已完整
                    lastPlanError = err;
                    break;
                }
                if (size < 16) break; // 返回数据不足以容纳一个 GUID
                var guid = new Guid(buf);
                plans.Add(new PlanInfo { Guid = guid, Name = GetFriendlyName(guid) });
            }

            IntPtr activePtr;
            if (PowerGetActiveScheme(IntPtr.Zero, out activePtr) == 0 && activePtr != IntPtr.Zero)
            {
                try
                {
                    Guid active = (Guid)Marshal.PtrToStructure(activePtr, typeof(Guid));
                    foreach (PlanInfo p in plans) p.IsActive = (p.Guid == active);
                }
                finally { LocalFree(activePtr); } // 按 API 契约用 LocalFree 释放，异常路径同样安全
            }

            // 排序：性能从弱到强 —— 弱档 → 中间档 → 强档（关键词组可在 ini 里配置）；同级按名称
            plans.Sort((a, b) =>
            {
                int r = PlanRank(a.Name).CompareTo(PlanRank(b.Name));
                return r != 0 ? r : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            lastPlans = plans;
            return plans;
        }

        private int PlanRank(string name)
        {
            if (ContainsAny(name, cfg.StrongWords)) return 2;
            if (ContainsAny(name, cfg.MidWords)) return 1;
            if (ContainsAny(name, cfg.WeakWords)) return 0;
            return 1; // 未识别的计划按中间档处理
        }

        private static bool ContainsAny(string name, string[] words)
        {
            foreach (string w in words)
            {
                if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string GetFriendlyName(Guid schemeGuid)
        {
            uint size = 0;
            Guid scheme = schemeGuid;
            uint err = PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (err != 0 || size == 0) return schemeGuid.ToString("B").ToUpperInvariant();

            byte[] buf = new byte[size];
            Guid scheme2 = schemeGuid;
            err = PowerReadFriendlyName(IntPtr.Zero, ref scheme2, IntPtr.Zero, IntPtr.Zero, buf, ref size);
            if (err != 0 || size < 2) return schemeGuid.ToString("B").ToUpperInvariant();

            string name = Encoding.Unicode.GetString(buf).TrimEnd('\0');
            return string.IsNullOrEmpty(name) ? schemeGuid.ToString("B").ToUpperInvariant() : name;
        }

        // ---- 开机自启动（HKCU Run 键，不需要管理员权限） ----

        private bool IsAutoRun()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    return key != null && key.GetValue(RunValueName) != null;
                }
            }
            catch { return false; }
        }

        // 返回是否写入成功；失败由调用方提示，不影响程序继续运行
        private bool SetAutoRun(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return false;
                    if (enable) key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue(RunValueName, false);
                }
                cfg.StartWithWindows = enable;
                try { cfg.Save(); } catch { }
                return true;
            }
            catch { return false; }
        }

        // exe 被移动后自动修正自启动注册表里的路径；失败仅局部处理
        private void FixAutoRunPath()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    string value = key.GetValue(RunValueName) as string;
                    string expected = "\"" + Application.ExecutablePath + "\"";
                    if (value != null && value != expected) key.SetValue(RunValueName, expected);
                }
            }
            catch { }
        }

        // 旧版 Run 值只在新值写入成功后删除，保留回滚能力
        private void MigrateLegacyAutoRun()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    object legacy = key.GetValue(LegacyRunValueName);
                    if (legacy == null) return;
                    string expected = "\"" + Application.ExecutablePath + "\"";
                    object current = key.GetValue(RunValueName);
                    if (current == null || (current as string) != expected)
                    {
                        key.SetValue(RunValueName, legacy as string ?? expected);
                    }
                    current = key.GetValue(RunValueName);
                    if ((current as string) == expected) key.DeleteValue(LegacyRunValueName, false);
                }
            }
            catch { }
        }

        // ---- 图标：渐变圆角方块 + 白色电池（内含闪电），颜色随档位变化 ----

        // 档位语义：绿=弱档（电影/安静），蓝=中档（AI/日常），红=强档（游戏/高性能）
        private void ApplyIconForActive(List<PlanInfo> plans)
        {
            PlanInfo active = null;
            foreach (PlanInfo p in plans) { if (p.IsActive) { active = p; break; } }
            int rank = active != null ? PlanRank(active.Name) : 1;

            Icon newIcon = CreateIcon(rank);
            Icon old = currentIcon;
            tray.Icon = newIcon;
            currentIcon = newIcon;
            if (old != null) old.Dispose();
        }

        private static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        // 各档位主题色（iOS 系统色系）：图标与菜单色点共用
        private static void ThemePalette(int rank, out Color top, out Color mid, out Color bottom, out Color inner)
        {
            if (rank == 0)      { top = C(0x6E, 0xE9, 0x97); mid = C(0x34, 0xC7, 0x59); bottom = C(0x1F, 0xA8, 0x45); inner = C(0x1B, 0x9A, 0x3E); }
            else if (rank == 2) { top = C(0xFF, 0x8A, 0x78); mid = C(0xFF, 0x3B, 0x30); bottom = C(0xDE, 0x2C, 0x22); inner = C(0xC8, 0x28, 0x1F); }
            else                { top = C(0x64, 0xB5, 0xFF); mid = C(0x0A, 0x84, 0xFF); bottom = C(0x00, 0x63, 0xD6); inner = C(0x00, 0x59, 0xC2); }
        }

        private static Icon CreateIcon(int rank)
        {
            // 按“托盘真实显示尺寸”出图：超采样绘制后高质量缩到目标尺寸，系统零缩放显示。
            int target = (int)Math.Round(16f * DeviceDpi / 96f);
            if (target < 16) target = 16;
            if (target > 64) target = 64;

            using (Bitmap bmp = RenderIconBitmap(rank, target))
            {
                IntPtr hIcon = bmp.GetHicon();
                try { return (Icon)Icon.FromHandle(hIcon).Clone(); }
                finally { DestroyIcon(hIcon); }
            }
        }

        // 2x（小尺寸 4x）超采样画布绘制（画法使用 64 逻辑坐标），再双三次缩到 size
        internal static Bitmap RenderIconBitmap(int rank, int size)
        {
            bool small = size <= 28; // 托盘 16~20px：细节会被插值抹平，改走简化画法
            int ss = Math.Max(2, size * (small ? 4 : 2));
            using (var design = new Bitmap(ss, ss))
            using (Graphics gd = Graphics.FromImage(design))
            {
                gd.SmoothingMode = SmoothingMode.AntiAlias;
                gd.ScaleTransform(ss / 64f, ss / 64f);
                DrawIconArtwork(gd, rank, small);

                var bmp = new Bitmap(size, size);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.DrawImage(design, new Rectangle(0, 0, size, size), new Rectangle(0, 0, ss, ss), GraphicsUnit.Pixel);
                }
                return bmp;
            }
        }

        private static void DrawIconArtwork(Graphics gd, int rank, bool small)
        {
            Color top, mid, bottom, inner;
            ThemePalette(rank, out top, out mid, out bottom, out inner);

            using (GraphicsPath tile = Squircle(new RectangleF(0.5f, 0.5f, 63f, 63f)))
            {
                using (var gradient = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), top, bottom, 90f))
                {
                    var blend = new ColorBlend(3);
                    blend.Colors = new[] { top, mid, bottom };
                    blend.Positions = new[] { 0f, 0.55f, 1f };
                    gradient.InterpolationColors = blend;
                    gd.FillPath(gradient, tile);
                }
                // 顶部一层极淡的受光；小尺寸上它只会让电池边缘发灰，故省略
                if (!small)
                {
                    gd.SetClip(tile);
                    using (var sheen = new LinearGradientBrush(new RectangleF(0f, 0f, 64f, 30f),
                        Color.FromArgb(26, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        gd.FillRectangle(sheen, new RectangleF(0f, 0f, 64f, 30f));
                    gd.ResetClip();
                }
            }

            // 实心白电池 + 档位色闪电：小尺寸时主体放大、闪电加粗，否则缩到 20px 直接糊掉
            RectangleF bodyRect = small ? new RectangleF(11f, 21.5f, 36f, 21f) : new RectangleF(13f, 22.5f, 32f, 19f);
            RectangleF capRect = small ? new RectangleF(49.5f, 27f, 6f, 11f) : new RectangleF(47.5f, 27.5f, 5f, 9f);
            using (var white = new SolidBrush(Color.White))
            {
                using (GraphicsPath body = RoundedRect(bodyRect, small ? 5.5f : 5f))
                    gd.FillPath(white, body);
                using (GraphicsPath cap = RoundedRect(capRect, small ? 2.4f : 2.2f))
                    gd.FillPath(white, cap);
            }
            using (GraphicsPath bolt = BoltPath(29f, 32f, small ? 1.15f : 1f))
            {
                using (var fill = new SolidBrush(inner))
                    gd.FillPath(fill, bolt);
                using (var rounder = new Pen(inner, small ? 3.4f : 2f) { LineJoin = LineJoin.Round })
                    gd.DrawPath(rounder, bolt);
            }
        }

        // 六段式闪电（圆角拐点），中心 + 缩放可调
        internal static GraphicsPath BoltPath(float cx, float cy, float s)
        {
            PointF[] pts =
            {
                new PointF(cx + 2.5f * s, cy - 6f * s),
                new PointF(cx - 4.5f * s, cy + 1.5f * s),
                new PointF(cx - 0.5f * s, cy + 1.5f * s),
                new PointF(cx - 2.5f * s, cy + 6f * s),
                new PointF(cx + 4.5f * s, cy - 2f * s),
                new PointF(cx + 0.5f * s, cy - 2f * s)
            };
            var path = new GraphicsPath();
            path.AddPolygon(pts);
            return path;
        }

        // /export-icons：导出三档图标 PNG（256px）到 assets/，供 README 配图
        internal static void ExportIcons(string dir)
        {
            string[] names = { "green", "blue", "red" };
            string outDir = Path.Combine(dir, "assets");
            Directory.CreateDirectory(outDir);
            for (int rank = 0; rank < 3; rank++)
            {
                string file = Path.Combine(outDir, "icon-" + names[rank] + ".png");
                using (Bitmap bmp = RenderIconBitmap(rank, 256))
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        // iOS 风格连续圆角：超椭圆 |x/a|^n + |y/b|^n = 1（n≈5），采样成多边形
        private static GraphicsPath Squircle(RectangleF r)
        {
            var path = new GraphicsPath();
            const int steps = 192;
            const double n = 5.0;
            double p = 2.0 / n;
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float a = r.Width / 2f;
            float b = r.Height / 2f;
            PointF[] pts = new PointF[steps];
            for (int i = 0; i < steps; i++)
            {
                double t = 2.0 * Math.PI * i / steps;
                double ct = Math.Cos(t);
                double st = Math.Sin(t);
                pts[i] = new PointF(
                    (float)(cx + a * Math.Sign(ct) * Math.Pow(Math.Abs(ct), p)),
                    (float)(cy + b * Math.Sign(st) * Math.Pow(Math.Abs(st), p)));
            }
            path.AddPolygon(pts);
            return path;
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Y, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.X, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        // ---- 托盘弹出菜单的圆角与 DPI 度量 ----

        // 度量基准：设计稿在这台 120 DPI（125%）机器上定稿，故以 120 为锚点等比缩放。
        // 120 DPI 时 S() 恒等（与已验收稿逐像素一致），100%/150% 机器上留白与色点跟着字号一起缩。
        private static readonly float DeviceDpi = GetDeviceDpi();

        private static float GetDeviceDpi()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX;
        }

        private static int S(int designPx)
        {
            return (int)Math.Round(designPx * DeviceDpi / 120f);
        }

        private static float S(float designPx)
        {
            return designPx * DeviceDpi / 120f;
        }

        // ---- UI 字体：内嵌 Poppins Bold（SIL OFL 开源，进程内注册，免安装），加载失败回退微软雅黑 ----

        [DllImport("gdi32.dll")]
        private static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, ref uint pcFonts);

        private static readonly PrivateFontCollection privateFonts = new PrivateFontCollection();
        private static readonly FontFamily uiFamily = LoadUiFontFamily();

        // AddFontMemResourceEx 只让 GDI 看到字体；GDI+ 的家族解析必须走 PrivateFontCollection，
        // 否则 new Font("Poppins") 会静默回退到 Microsoft Sans Serif，标题和数字全是错的字体。
        private static FontFamily LoadUiFontFamily()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("PowerHUB.Fonts.PoppinsBold.ttf"))
                {
                    if (s == null) return null;
                    byte[] data = new byte[s.Length];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int n = s.Read(data, read, data.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    IntPtr mem = Marshal.AllocHGlobal(data.Length); // 内存需在进程生命周期内保留，供 GDI 取字形
                    Marshal.Copy(data, 0, mem, data.Length);
                    uint count = 0;
                    AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, ref count);
                    privateFonts.AddMemoryFont(mem, data.Length);
                    return privateFonts.Families.Length > 0 ? privateFonts.Families[0] : null;
                }
            }
            catch { return null; }
        }

        private static Font UiFont(float size, FontStyle style)
        {
            return uiFamily != null ? new Font(uiFamily, size, style) : new Font(UiTextFamily, size, style);
        }

        // 中文正文用系统字体（Poppins 没有中文字形，混排会回退得很难看）；字号按设计锚点 120 DPI 等比缩放
        private const string UiTextFamily = "Microsoft YaHei UI";

        private static Font F(string family, float designPt, FontStyle style)
        {
            float pt = designPt * DeviceDpi / 120f;
            if (string.Equals(family, "Poppins", StringComparison.OrdinalIgnoreCase) && uiFamily != null)
                return new Font(uiFamily, pt, style);
            return new Font(family, pt, style);
        }

        // ---- 托盘悬浮面板：控制中心风格（卡片 / 磁贴 / 底部工具条），不提供独立主窗口 ----
        private sealed class TrayPopupForm : Form
        {
            private readonly TrayContext owner;
            private List<PlanInfo> plans;
            private bool autoRun;
            private List<BatteryReading> readings;
            private readonly List<PopupDeviceRow> deviceRows = new List<PopupDeviceRow>();
            private bool settingsOpen;
            private readonly Timer fadeTimer;

            private const int DesignWidth = 372;
            private const int Pad = 14;
            private const int Gap = 8;

            private static Color Bg { get { return UiColors.Background; } }
            private static Color Card { get { return UiColors.Card; } }
            private static Color CardBorder { get { return UiColors.CardBorder; } }
            private static Color Track { get { return UiColors.Track; } }
            private static Color TextMain { get { return UiColors.TextMain; } }
            private static Color TextSub { get { return UiColors.TextSub; } }
            private static Color IconInk { get { return UiColors.IconInk; } }
            private static Color LowColor { get { return UiColors.Low; } }
            private static Color ChargingColor { get { return UiColors.Charging; } }

            private static readonly Font FontBrand = TrayContext.F("Poppins", 11.5f, FontStyle.Bold);
            private static readonly Font FontSection = TrayContext.F(UiTextFamily, 8.4f, FontStyle.Bold);
            private static readonly Font FontName = TrayContext.F(UiTextFamily, 9.4f, FontStyle.Bold);
            private static readonly Font FontCaption = TrayContext.F(UiTextFamily, 8.2f, FontStyle.Regular);
            private static readonly Font FontPercent = TrayContext.F("Poppins", 15f, FontStyle.Bold);
            private static readonly Font FontChip = TrayContext.F(UiTextFamily, 8.2f, FontStyle.Regular);

            public TrayPopupForm(TrayContext owner, List<PlanInfo> plans, bool autoRun, List<BatteryReading> readings)
            {
                this.owner = owner;
                this.plans = plans ?? new List<PlanInfo>();
                this.autoRun = autoRun;
                this.readings = readings ?? new List<BatteryReading>();
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                BackColor = Bg;
                Padding = Padding.Empty;
                DoubleBuffered = true;
                Opacity = 0D;
                System.ComponentModel.Container container = new System.ComponentModel.Container();
                fadeTimer = new Timer(container) { Interval = 12 };
                fadeTimer.Tick += delegate
                {
                    double value = Opacity + 0.12;
                    if (value >= 1D) { Opacity = 1D; fadeTimer.Stop(); }
                    else Opacity = value;
                };
                BuildMainView();
            }

            internal void StartFadeIn()
            {
                Opacity = 0D;
                fadeTimer.Stop();
                fadeTimer.Start();
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                    cp.ExStyle |= 0x00000080;    // WS_EX_TOOLWINDOW
                    return cp;
                }
            }

            public void RefreshData(List<PlanInfo> newPlans, bool currentAutoRun, List<BatteryReading> newReadings)
            {
                plans = newPlans ?? new List<PlanInfo>();
                autoRun = currentAutoRun;
                readings = newReadings ?? new List<BatteryReading>();
                Rebuild();
            }

            private void Rebuild()
            {
                if (settingsOpen) BuildSettingsView();
                else BuildMainView();
            }

            // 电量刷新：设备集合不变时原地更新各行，避免重建控件导致的闪烁
            public void UpdateDeviceReadings(List<BatteryReading> newReadings)
            {
                if (newReadings == null) return;
                if (settingsOpen) { readings = newReadings; return; }
                if (DeviceSignature(newReadings) != DeviceSignature(readings))
                {
                    readings = newReadings;
                    BuildMainView();
                    return;
                }
                readings = newReadings;
                foreach (PopupDeviceRow row in deviceRows)
                {
                    foreach (BatteryReading r in newReadings)
                    {
                        if (r.DeviceId == row.Key) { row.SetReading(r); break; }
                    }
                }
            }

            private static string DeviceSignature(List<BatteryReading> list)
            {
                if (list == null) return "";
                StringBuilder sb = new StringBuilder();
                foreach (BatteryReading r in list) sb.Append(r.DeviceId).Append('|');
                return sb.ToString();
            }

            private void BuildMainView()
            {
                settingsOpen = false;
                ClearControls();
                deviceRows.Clear();
                int w = TrayContext.S(DesignWidth);
                int x = TrayContext.S(Pad);
                int innerW = w - x * 2;
                int gap = TrayContext.S(Gap);
                int y = TrayContext.S(Pad);

                int headerH = TrayContext.S(66);
                PopupHeader header = new PopupHeader(GetActiveModeText(), GetActiveRank());
                header.SetBounds(x, y, innerW, headerH);
                Controls.Add(header);

                string themeText = ThemeShortText();
                int chipW = TextRenderer.MeasureText(themeText, FontChip).Width + TrayContext.S(24);
                PopupChipButton themeChip = new PopupChipButton(themeText);
                themeChip.SetBounds(x + innerW - chipW - TrayContext.S(12), y + (headerH - TrayContext.S(24)) / 2, chipW, TrayContext.S(24));
                themeChip.Click += delegate { owner.CycleTheme(); };
                Controls.Add(themeChip);
                themeChip.BringToFront(); // WinForms 中先加入的控件在最上层，必须显式提到前面
                y += headerH + TrayContext.S(16);

                if (owner.cfg.ShowPowerPlan && plans.Count > 0)
                {
                    AddSectionLabel(x, ref y, innerW, "电源模式");
                    int n = plans.Count;
                    int cols = n <= 4 ? n : 1;
                    int rows = (n + cols - 1) / cols;
                    int tileH = cols == 1 ? TrayContext.S(48) : TrayContext.S(74);
                    int tileW = (innerW - gap * (cols - 1)) / cols;
                    for (int i = 0; i < n; i++)
                    {
                        PlanInfo plan = plans[i];
                        int r = i / cols, c = i % cols;
                        PopupPlanTile tile = new PopupPlanTile(plan.Name, owner.PlanRank(plan.Name), plan.IsActive, cols == 1);
                        tile.SetBounds(x + c * (tileW + gap), y + r * (tileH + gap), tileW, tileH);
                        Guid guid = plan.Guid;
                        tile.Click += delegate { owner.ClosePopupMenu(); owner.ActivatePlan(guid); };
                        Controls.Add(tile);
                    }
                    y += rows * tileH + (rows - 1) * gap + TrayContext.S(16);
                }

                if (owner.cfg.ShowDeviceBattery && readings.Count > 0)
                {
                    AddSectionLabel(x, ref y, innerW, "已连接设备");
                    int rowH = TrayContext.S(80);
                    for (int i = 0; i < readings.Count; i++)
                    {
                        PopupDeviceRow row = new PopupDeviceRow(readings[i]);
                        row.SetBounds(x, y, innerW, rowH);
                        Controls.Add(row);
                        deviceRows.Add(row);
                        y += rowH + gap;
                    }
                    y += TrayContext.S(16) - gap;
                }

                AutoStartRow autoRow = new AutoStartRow(autoRun);
                autoRow.SetBounds(x, y, innerW, TrayContext.S(46));
                autoRow.Click += delegate
                {
                    bool want = !owner.IsAutoRun();
                    bool ok = owner.SetAutoRun(want);
                    autoRun = owner.SafeIsAutoRun();
                    if (!ok || autoRun != want)
                    {
                        try
                        {
                            owner.tray.BalloonTipTitle = "设置失败";
                            owner.tray.BalloonTipText = want
                                ? "无法启用开机自动启动（注册表写入失败）。"
                                : "无法取消开机自动启动（注册表写入失败）。";
                            owner.tray.ShowBalloonTip(2000);
                        }
                        catch { }
                    }
                    BuildMainView();
                };
                Controls.Add(autoRow);
                y += TrayContext.S(46) + TrayContext.S(16);

                int btnH = TrayContext.S(40);
                int gearW = TrayContext.S(40);
                int btnW = (innerW - gearW - gap * 3) / 3;
                PopupFooterButton refreshButton = new PopupFooterButton("刷新", RowGlyph.Refresh, false);
                refreshButton.SetBounds(x, y, btnW, btnH);
                refreshButton.Click += delegate { owner.ForceRefresh(); };
                Controls.Add(refreshButton);

                PopupFooterButton optionsButton = new PopupFooterButton("电源选项", RowGlyph.Sliders, false);
                optionsButton.SetBounds(x + btnW + gap, y, btnW, btnH);
                optionsButton.Click += delegate
                {
                    owner.ClosePopupMenu();
                    TrayContext.OpenPowerOptions();
                };
                Controls.Add(optionsButton);

                PopupFooterButton exitButton = new PopupFooterButton("退出", RowGlyph.LogOut, true);
                exitButton.SetBounds(x + (btnW + gap) * 2, y, btnW, btnH);
                exitButton.Click += delegate { owner.ExitApp(); };
                Controls.Add(exitButton);

                PopupFooterButton settingsButton = new PopupFooterButton("", RowGlyph.Gear, false);
                settingsButton.AccessibleName = "设置";
                settingsButton.SetBounds(x + (btnW + gap) * 3, y, gearW, btnH);
                settingsButton.Click += delegate { BuildSettingsView(); };
                Controls.Add(settingsButton);
                y += btnH + TrayContext.S(Pad);

                ClientSize = new Size(w, y);
                ApplyPopupRegion();
            }

            internal void BuildSettingsView()
            {
                settingsOpen = true;
                ClearControls();
                deviceRows.Clear();
                int w = TrayContext.S(DesignWidth);
                int x = TrayContext.S(Pad);
                int innerW = w - x * 2;
                int gap = TrayContext.S(Gap);
                int y = TrayContext.S(Pad);

                int headerH = TrayContext.S(66);
                PopupHeader header = new PopupHeader("设置", GetActiveRank());
                header.SetBounds(x, y, innerW, headerH);
                Controls.Add(header);
                y += headerH + TrayContext.S(16);

                int rowH = TrayContext.S(54);

                AddSectionLabel(x, ref y, innerW, "外观");
                PopupSegmentRow themeRow = new PopupSegmentRow("主题",
                    new string[] { "跟随系统", "浅色", "深色" },
                    ThemeManager.Mode == "Light" ? 1 : ThemeManager.Mode == "Dark" ? 2 : 0,
                    delegate(int i) { owner.SetTheme(i == 0 ? "System" : i == 1 ? "Light" : "Dark"); });
                themeRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(themeRow);
                y += rowH + gap;

                AddSectionLabel(x, ref y, innerW, "设备电量");

                PopupToggleRow monitorRow = new PopupToggleRow("电量监控", "轮询 2.4G 接收器读取外设电量",
                    owner.cfg.DeviceBatteryEnabled,
                    delegate(bool on)
                    {
                        owner.cfg.DeviceBatteryEnabled = on;
                        owner.SaveConfig();
                        owner.RestartDeviceMonitor();
                    });
                monitorRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(monitorRow);
                y += rowH + gap;

                PopupToggleRow alertRow = new PopupToggleRow("低电量提醒", "跌破阈值且未充电时弹一次气泡",
                    owner.cfg.LowBatteryAlert,
                    delegate(bool on)
                    {
                        owner.cfg.LowBatteryAlert = on;
                        owner.SaveConfig();
                        if (owner.deviceManager != null) owner.deviceManager.LowBatteryAlert = on;
                    });
                alertRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(alertRow);
                y += rowH + gap;

                PopupStepperRow thresholdRow = null;
                thresholdRow = new PopupStepperRow("低电量阈值", "低于该百分比视为低电量",
                    owner.cfg.LowBatteryThreshold + "%",
                    delegate(int step)
                    {
                        int value = owner.cfg.LowBatteryThreshold + step * 5;
                        if (value < 5) value = 5;
                        if (value > 50) value = 50;
                        owner.cfg.LowBatteryThreshold = value;
                        owner.SaveConfig();
                        if (owner.deviceManager != null) owner.deviceManager.LowBatteryThreshold = value;
                        thresholdRow.SetValueText(value + "%");
                    });
                thresholdRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(thresholdRow);
                y += rowH + gap;

                PopupStepperRow intervalRow = null;
                intervalRow = new PopupStepperRow("刷新间隔", "后台轮询电量的周期",
                    owner.cfg.RefreshInterval + " 秒",
                    delegate(int step)
                    {
                        int value = owner.cfg.RefreshInterval + step * 5;
                        if (value < 5) value = 5;
                        if (value > 300) value = 300;
                        owner.cfg.RefreshInterval = value;
                        owner.SaveConfig();
                        owner.RestartDeviceMonitor();
                        intervalRow.SetValueText(value + " 秒");
                    });
                intervalRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(intervalRow);
                y += rowH + gap;

                PopupToggleRow keepRow = new PopupToggleRow("保留上次读数", "休眠或关机时仍显示最后电量",
                    owner.cfg.KeepLastReading,
                    delegate(bool on)
                    {
                        owner.cfg.KeepLastReading = on;
                        owner.SaveConfig();
                        owner.RestartDeviceMonitor();
                    });
                keepRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(keepRow);
                y += rowH + gap;

                PopupToggleRow disconnectedRow = new PopupToggleRow("显示已断开设备", "接收器拔出后仍在列表保留该设备",
                    owner.cfg.ShowDisconnected,
                    delegate(bool on)
                    {
                        owner.cfg.ShowDisconnected = on;
                        owner.SaveConfig();
                        owner.RestartDeviceMonitor();
                    });
                disconnectedRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(disconnectedRow);
                y += rowH + gap;

                PopupToggleRow standardRow = new PopupToggleRow("标准 HID 电量（实验）", "只读声明 Battery Strength 的未知设备",
                    owner.cfg.StandardHidBattery,
                    delegate(bool on)
                    {
                        owner.cfg.StandardHidBattery = on;
                        owner.SaveConfig();
                        owner.RestartDeviceMonitor();
                    });
                standardRow.SetBounds(x, y, innerW, rowH);
                Controls.Add(standardRow);
                y += rowH + TrayContext.S(16);

                int btnH = TrayContext.S(40);
                int btnW = (innerW - gap) / 2;
                PopupFooterButton backButton = new PopupFooterButton("返回", RowGlyph.ArrowLeft, false);
                backButton.SetBounds(x, y, btnW, btnH);
                backButton.Click += delegate { BuildMainView(); };
                Controls.Add(backButton);

                PopupFooterButton exitButton = new PopupFooterButton("退出", RowGlyph.LogOut, true);
                exitButton.SetBounds(x + btnW + gap, y, btnW, btnH);
                exitButton.Click += delegate { owner.ExitApp(); };
                Controls.Add(exitButton);
                y += btnH + TrayContext.S(Pad);

                ClientSize = new Size(w, y);
                ApplyPopupRegion();
            }

            private void AddSectionLabel(int x, ref int y, int width, string text)
            {
                PopupSectionLabel label = new PopupSectionLabel(text);
                label.SetBounds(x + TrayContext.S(4), y, width - TrayContext.S(8), TrayContext.S(18));
                Controls.Add(label);
                y += TrayContext.S(18) + TrayContext.S(8);
            }

            private string GetActiveModeText()
            {
                foreach (PlanInfo p in plans)
                    if (p.IsActive) return "当前：" + p.Name;
                return "当前：未知模式";
            }

            private int GetActiveRank()
            {
                foreach (PlanInfo p in plans)
                    if (p.IsActive) return owner.PlanRank(p.Name);
                return 1;
            }

            private static string ThemeShortText()
            {
                if (string.Equals(ThemeManager.Mode, "Light", StringComparison.OrdinalIgnoreCase)) return "浅色主题";
                if (string.Equals(ThemeManager.Mode, "Dark", StringComparison.OrdinalIgnoreCase)) return "深色主题";
                return "跟随系统";
            }

            private void ClearControls()
            {
                for (int i = Controls.Count - 1; i >= 0; i--)
                {
                    Control c = Controls[i];
                    Controls.RemoveAt(i);
                    c.Dispose();
                }
            }

            private void ApplyPopupRegion()
            {
                Region old = Region;
                using (GraphicsPath path = TrayContext.RoundedRect(new RectangleF(0, 0, Width, Height), TrayContext.S(16)))
                    Region = new Region(path);
                if (old != null) old.Dispose();
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(ThemeManager.IsDark ? Color.FromArgb(64, 70, 84) : Color.FromArgb(214, 219, 228)))
                using (GraphicsPath path = TrayContext.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), TrayContext.S(16)))
                    e.Graphics.DrawPath(pen, path);
            }

            // ---- 配色工具 ----

            private static Color Mix(Color a, Color b, float t)
            {
                return Color.FromArgb(
                    (int)Math.Round(a.R + (b.R - a.R) * t),
                    (int)Math.Round(a.G + (b.G - a.G) * t),
                    (int)Math.Round(a.B + (b.B - a.B) * t));
            }

            private static Color Accent(int rank)
            {
                return rank == 0 ? Color.FromArgb(52, 199, 89) : rank == 2 ? Color.FromArgb(255, 59, 48) : Color.FromArgb(0, 122, 255);
            }

            private static Color AccentLight(int rank)
            {
                return Mix(Accent(rank), Color.White, 0.22f);
            }

            private static Color Tint(int rank)
            {
                return ThemeManager.IsDark
                    ? Mix(Accent(rank), Color.FromArgb(40, 44, 54), 0.74f)
                    : Mix(Accent(rank), Color.White, 0.86f);
            }

            private static Color DangerInk()
            {
                return ThemeManager.IsDark ? Color.FromArgb(255, 138, 128) : Color.FromArgb(200, 44, 34);
            }

            private static Color DangerFill()
            {
                return ThemeManager.IsDark ? Color.FromArgb(66, 38, 38) : Color.FromArgb(255, 236, 233);
            }

            // 卡片底：圆角填充 + 1px 发丝描边
            private static void PaintCard(Graphics g, RectangleF r, float radius, Color fill, Color border)
            {
                using (GraphicsPath path = TrayContext.RoundedRect(r, radius))
                using (SolidBrush brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (border.A == 0) return;
                RectangleF inset = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
                using (GraphicsPath path = TrayContext.RoundedRect(inset, Math.Max(1f, radius - 0.5f)))
                using (Pen pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            // 字体度量换算：不同字体的行框高度差别很大（Poppins 约 1.4em，雅黑约 1.32em），
            // 混排时按基线对齐才不会被裁切或错位。
            private static int AscentPx(Graphics g, Font font)
            {
                FontFamily family = font.FontFamily;
                float em = family.GetEmHeight(font.Style);
                if (em <= 0f) em = 1f;
                return (int)Math.Round(family.GetCellAscent(font.Style) / em * font.SizeInPoints * g.DpiY / 72f);
            }

            private static int DescentPx(Graphics g, Font font)
            {
                FontFamily family = font.FontFamily;
                float em = family.GetEmHeight(font.Style);
                if (em <= 0f) em = 1f;
                return (int)Math.Round(family.GetCellDescent(font.Style) / em * font.SizeInPoints * g.DpiY / 72f);
            }

            // 让该字体的行框在 [top, top+height] 内垂直居中，返回此时基线所在的 y
            private static int BaselineForCenteredLine(Graphics g, Font font, int top, int height)
            {
                int ascent = AscentPx(g, font);
                int line = ascent + DescentPx(g, font);
                return top + (height - line) / 2 + ascent;
            }

            private static void DrawOnBaseline(Graphics g, string text, Font font, int x, int width, int baselineY, Color color, TextFormatFlags horizontal)
            {
                int ascent = AscentPx(g, font);
                int descent = DescentPx(g, font);
                Rectangle rect = new Rectangle(x, baselineY - ascent, width, ascent + descent + TrayContext.S(4));
                TextRenderer.DrawText(g, text, font, rect, color,
                    horizontal | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }

            private enum RowGlyph { Power, Refresh, Sliders, LogOut, Gear, ArrowLeft }

            // 开关绘制：供自启动行与设置页复用
            private static void DrawToggle(Graphics g, int x, int y, bool on)
            {
                int trackW = TrayContext.S(42), trackH = TrayContext.S(24);
                Rectangle track = new Rectangle(x, y, trackW, trackH);
                using (GraphicsPath path = TrayContext.RoundedRect(track, trackH / 2f))
                using (SolidBrush b = new SolidBrush(on ? UiColors.Normal : Track)) g.FillPath(b, path);
                int knob = trackH - TrayContext.S(6);
                int knobX = on ? track.Right - knob - TrayContext.S(3) : track.X + TrayContext.S(3);
                using (SolidBrush shadow = new SolidBrush(Color.FromArgb(36, 20, 30, 50)))
                    g.FillEllipse(shadow, knobX, track.Y + TrayContext.S(4), knob, knob);
                using (SolidBrush b = new SolidBrush(Color.White))
                    g.FillEllipse(b, knobX, track.Y + TrayContext.S(3), knob, knob);
            }

            // 动作图标：Lucide 风格，统一 16×16 设计网格、1.4 线宽、圆角端点
            private static void DrawRowGlyph(Graphics g, Rectangle slot, RowGlyph kind, Color color)
            {
                float size = TrayContext.S(16f);
                float left = slot.X + (slot.Width - size) / 2f;
                float top = slot.Y + (slot.Height - size) / 2f;
                GraphicsState state = g.Save();
                g.TranslateTransform(left, top);
                g.ScaleTransform(size / 16f, size / 16f);
                using (Pen pen = new Pen(color, 1.7f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    if (kind == RowGlyph.Power)
                    {
                        g.DrawLine(pen, 8f, 2f, 8f, 7.2f);
                        g.DrawArc(pen, 3.4f, 4.1f, 9.2f, 9.2f, 300f, 300f);
                    }
                    else if (kind == RowGlyph.Refresh)
                    {
                        g.DrawArc(pen, 2f, 2f, 12f, 12f, 180f, 156f);
                        g.DrawLines(pen, new PointF[] { new PointF(14f, 2f), new PointF(14f, 5.33f), new PointF(10.67f, 5.33f) });
                        g.DrawArc(pen, 2f, 2f, 12f, 12f, 0f, 156f);
                        g.DrawLines(pen, new PointF[] { new PointF(5.33f, 14f), new PointF(2f, 14f), new PointF(2f, 10.67f) });
                    }
                    else if (kind == RowGlyph.Sliders)
                    {
                        g.DrawLine(pen, 14f, 2.67f, 9.33f, 2.67f);
                        g.DrawLine(pen, 6.67f, 2.67f, 2f, 2.67f);
                        g.DrawLine(pen, 9.33f, 1.33f, 9.33f, 4f);
                        g.DrawLine(pen, 14f, 8f, 8f, 8f);
                        g.DrawLine(pen, 5.33f, 8f, 2f, 8f);
                        g.DrawLine(pen, 5.33f, 6.67f, 5.33f, 9.33f);
                        g.DrawLine(pen, 14f, 13.33f, 10.67f, 13.33f);
                        g.DrawLine(pen, 8f, 13.33f, 2f, 13.33f);
                        g.DrawLine(pen, 10.67f, 12f, 10.67f, 14.67f);
                    }
                    else if (kind == RowGlyph.LogOut)
                    {
                        using (GraphicsPath door = new GraphicsPath())
                        {
                            door.AddLine(6f, 14f, 3.33f, 14f);
                            door.AddArc(2f, 11.33f, 2.67f, 2.67f, 90f, 90f);
                            door.AddLine(2f, 12.67f, 2f, 3.33f);
                            door.AddArc(2f, 2f, 2.67f, 2.67f, 180f, 90f);
                            door.AddLine(3.33f, 2f, 6f, 2f);
                            g.DrawPath(pen, door);
                        }
                        g.DrawLines(pen, new PointF[] { new PointF(10.67f, 11.33f), new PointF(14f, 8f), new PointF(10.67f, 4.67f) });
                        g.DrawLine(pen, 14f, 8f, 6f, 8f);
                    }
                    else if (kind == RowGlyph.ArrowLeft)
                    {
                        g.DrawLine(pen, 2.67f, 8f, 13.33f, 8f);
                        g.DrawLines(pen, new PointF[] { new PointF(6.67f, 4f), new PointF(2.67f, 8f), new PointF(6.67f, 12f) });
                    }
                    else
                    {
                        // 齿轮与其它图标同一 16 网格：圆半径 3.6、齿到 5.6，整体跨度约 12，和刷新/电源选项一致
                        g.DrawEllipse(pen, 4.4f, 4.4f, 7.2f, 7.2f);
                        g.DrawLine(pen, 11.4f, 8f, 13.6f, 8f);
                        g.DrawLine(pen, 4.6f, 8f, 2.4f, 8f);
                        g.DrawLine(pen, 9.7f, 5.06f, 10.8f, 3.15f);
                        g.DrawLine(pen, 6.3f, 5.06f, 5.2f, 3.15f);
                        g.DrawLine(pen, 6.3f, 10.94f, 5.2f, 12.85f);
                        g.DrawLine(pen, 9.7f, 10.94f, 10.8f, 12.85f);
                    }
                }
                g.Restore(state);
            }

            private sealed class PopupSectionLabel : Control
            {
                public PopupSectionLabel(string text)
                {
                    Text = text;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Font = FontSection;
                }
                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    TextRenderer.DrawText(e.Graphics, Text, FontSection, ClientRectangle, TextSub,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }
            }

            // 头部卡片：应用图标 + 标题 + 当前模式
            private sealed class PopupHeader : Control
            {
                private readonly string subtitle;
                private readonly int rank;
                private readonly Bitmap icon;

                public PopupHeader(string subtitle, int rank)
                {
                    this.subtitle = subtitle;
                    this.rank = rank;
                    icon = TrayContext.RenderIconBitmap(rank, Math.Max(16, TrayContext.S(42)));
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Font = FontName;
                }

                protected override void Dispose(bool disposing)
                {
                    if (disposing && icon != null) icon.Dispose();
                    base.Dispose(disposing);
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(15f), Card, CardBorder);

                    int d = TrayContext.S(42), left = TrayContext.S(13), top = (Height - d) / 2;
                    g.DrawImage(icon, new Rectangle(left, top, d, d));

                    int textX = left + d + TrayContext.S(12);
                    int textW = Width - textX - TrayContext.S(104);
                    DrawOnBaseline(g, "PowerHUB", FontBrand, textX, textW,
                        BaselineForCenteredLine(g, FontBrand, TrayContext.S(11), TrayContext.S(23)), TextMain, TextFormatFlags.Left);

                    int dotD = TrayContext.S(6), subY = TrayContext.S(35);
                    using (SolidBrush b = new SolidBrush(Accent(rank)))
                        g.FillEllipse(b, textX, subY + (TrayContext.S(18) - dotD) / 2, dotD, dotD);
                    TextRenderer.DrawText(g, subtitle, FontCaption,
                        new Rectangle(textX + dotD + TrayContext.S(6), subY, textW - dotD - TrayContext.S(6), TrayContext.S(18)), TextSub,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }
            }

            // 主题胶囊：点击在 跟随系统 / 浅色 / 深色 之间轮换
            private sealed class PopupChipButton : Control
            {
                private bool hovered;

                public PopupChipButton(string text)
                {
                    Text = text;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Card; // 胶囊叠在头部卡片上，底色必须与卡片一致，否则矩形底会在圆角外露出来
                    Cursor = Cursors.Hand;
                    Font = FontChip;
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), Height / 2f,
                        hovered ? UiColors.Hover : Track, CardBorder);
                    TextRenderer.DrawText(g, Text, FontChip, ClientRectangle, hovered ? TextMain : TextSub,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
            }

            // 电源模式磁贴：多列时竖排（图标在上），计划过多时退化为单列横排
            private sealed class PopupPlanTile : Control
            {
                private readonly string name;
                private readonly int rank;
                private readonly bool active;
                private readonly bool wide;
                private bool hovered;

                public PopupPlanTile(string name, int rank, bool active, bool wide)
                {
                    this.name = name;
                    this.rank = rank;
                    this.active = active;
                    this.wide = wide;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Cursor = Cursors.Hand;
                    Font = FontName;
                    AccessibleName = name;
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;

                    RectangleF rect = new RectangleF(0, 0, Width, Height);
                    float radius = TrayContext.S(13f);
                    Color accent = Accent(rank);
                    if (active)
                    {
                        using (GraphicsPath path = TrayContext.RoundedRect(rect, radius))
                        using (LinearGradientBrush brush = new LinearGradientBrush(rect, AccentLight(rank), accent, 90f))
                            g.FillPath(brush, path);
                    }
                    else
                    {
                        PaintCard(g, rect, radius, hovered ? UiColors.Hover : Card, CardBorder);
                    }

                    Color ink = active ? Color.White : TextMain;
                    Color chipFill = active ? Color.FromArgb(238, 255, 255, 255) : Tint(rank);
                    Color chipInk = accent;

                    if (wide)
                    {
                        int d = TrayContext.S(30), left = TrayContext.S(12), top = (Height - d) / 2;
                        Rectangle chip = new Rectangle(left, top, d, d);
                        using (SolidBrush b = new SolidBrush(chipFill)) g.FillEllipse(b, chip);
                        DrawBolt(g, chip, chipInk);
                        TextRenderer.DrawText(g, name, FontName,
                            new Rectangle(left + d + TrayContext.S(12), 0, Width - left - d - TrayContext.S(52), Height), ink,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                        if (active) DrawCheck(g, new Rectangle(Width - TrayContext.S(30), (Height - TrayContext.S(18)) / 2, TrayContext.S(18), TrayContext.S(18)), Color.White);
                        return;
                    }

                    int size = TrayContext.S(32);
                    Rectangle iconRect = new Rectangle((Width - size) / 2, TrayContext.S(13), size, size);
                    using (SolidBrush b = new SolidBrush(chipFill)) g.FillEllipse(b, iconRect);
                    DrawBolt(g, iconRect, chipInk);
                    TextRenderer.DrawText(g, name, FontName,
                        new Rectangle(TrayContext.S(6), TrayContext.S(48), Width - TrayContext.S(12), TrayContext.S(20)), ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }

                private static void DrawBolt(Graphics g, Rectangle slot, Color color)
                {
                    using (GraphicsPath bolt = TrayContext.BoltPath(slot.X + slot.Width / 2f, slot.Y + slot.Height / 2f, TrayContext.S(1.35f)))
                    {
                        using (SolidBrush fill = new SolidBrush(color)) g.FillPath(fill, bolt);
                        using (Pen rounder = new Pen(color, TrayContext.S(2.1f)) { LineJoin = LineJoin.Round })
                            g.DrawPath(rounder, bolt);
                    }
                }

                private static void DrawCheck(Graphics g, Rectangle slot, Color color)
                {
                    using (Pen pen = new Pen(color, TrayContext.S(1.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        g.DrawLines(pen, new PointF[]
                        {
                            new PointF(slot.X + slot.Width * 0.22f, slot.Y + slot.Height * 0.54f),
                            new PointF(slot.X + slot.Width * 0.42f, slot.Y + slot.Height * 0.74f),
                            new PointF(slot.X + slot.Width * 0.78f, slot.Y + slot.Height * 0.30f)
                        });
                    }
                }

                protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
            }

            // 设备卡片：图标 + 名称 + 状态说明 + 百分比 + 底部电量条
            private sealed class PopupDeviceRow : Control
            {
                private BatteryReading reading;
                private readonly string key;
                private readonly System.Windows.Forms.Timer animTimer;
                private float displayedPercent;
                private float targetPercent;

                public string Key { get { return key; } }

                public PopupDeviceRow(BatteryReading reading)
                {
                    this.reading = reading;
                    key = reading.DeviceId;
                    displayedPercent = targetPercent = ValueOf(reading);
                    animTimer = new System.Windows.Forms.Timer();
                    animTimer.Interval = 16;
                    animTimer.Tick += delegate { StepAnimation(); };
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Font = FontName;
                    AccessibleName = reading.DeviceName;
                }

                private static float ValueOf(BatteryReading r)
                {
                    if (!r.BatteryPercent.HasValue) return 0f;
                    return Math.Max(0f, Math.Min(100f, r.BatteryPercent.Value));
                }

                public void SetReading(BatteryReading r)
                {
                    reading = r;
                    AccessibleName = r.DeviceName;
                    float value = ValueOf(r);
                    if (Math.Abs(value - targetPercent) > 0.01f)
                    {
                        targetPercent = value;
                        if (!animTimer.Enabled) animTimer.Start();
                    }
                    else
                    {
                        targetPercent = value;
                        displayedPercent = value;
                    }
                    Invalidate();
                }

                // 电量变化时条宽缓动过去，百分比数字立即更新
                private void StepAnimation()
                {
                    float delta = targetPercent - displayedPercent;
                    if (Math.Abs(delta) < 0.4f)
                    {
                        displayedPercent = targetPercent;
                        animTimer.Stop();
                    }
                    else
                    {
                        displayedPercent += delta * 0.22f;
                    }
                    Invalidate();
                }

                protected override void Dispose(bool disposing)
                {
                    if (disposing)
                    {
                        animTimer.Stop();
                        animTimer.Dispose();
                    }
                    base.Dispose(disposing);
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(15f), Card, CardBorder);

                    int shown = reading.BatteryPercent.HasValue ? reading.BatteryPercent.Value : -1;
                    bool stale = !reading.IsFresh && shown >= 0;
                    Color stateColor = StatusColor(shown);
                    Color valueColor = shown < 0 || stale ? TextSub : stateColor;

                    int d = TrayContext.S(40), left = TrayContext.S(16), top = TrayContext.S(14);
                    Color tint, accent;
                    DevicePalette(reading.DeviceType, out tint, out accent);
                    using (GraphicsPath path = TrayContext.RoundedRect(new RectangleF(left, top, d, d), TrayContext.S(12f)))
                    using (SolidBrush b = new SolidBrush(tint)) g.FillPath(b, path);
                    DrawDeviceGlyph(g, new Rectangle(left, top, d, d), reading.DeviceType, accent);

                    int tx = left + d + TrayContext.S(13);
                    int pctW = TrayContext.S(66);
                    int textW = Width - tx - pctW - TrayContext.S(12);
                    // 名称与百分比按基线对齐：Poppins 行高约 1.4em，用行框居中会让大字号数字偏下甚至被裁
                    int baselineY = BaselineForCenteredLine(g, FontName, TrayContext.S(9), TrayContext.S(24));
                    DrawOnBaseline(g, reading.DeviceName, FontName, tx, textW, baselineY, TextMain, TextFormatFlags.Left);
                    DrawOnBaseline(g, shown >= 0 ? shown + "%" : "—", FontPercent,
                        Width - pctW - TrayContext.S(14), pctW, baselineY, valueColor, TextFormatFlags.Right);
                    TextRenderer.DrawText(g, Describe(reading), FontCaption,
                        new Rectangle(tx, TrayContext.S(34), textW, TrayContext.S(18)), valueColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

                    float barH = TrayContext.S(6f);
                    RectangleF trackRect = new RectangleF(left, Height - TrayContext.S(14) - barH, Width - left * 2, barH);
                    using (GraphicsPath path = TrayContext.RoundedRect(trackRect, barH / 2f))
                    using (SolidBrush b = new SolidBrush(Track)) g.FillPath(b, path);
                    if (displayedPercent > 0f)
                    {
                        float fillW = trackRect.Width * displayedPercent / 100f;
                        if (fillW < barH) fillW = barH;
                        RectangleF fillRect = new RectangleF(trackRect.X, trackRect.Y, Math.Min(trackRect.Width, fillW), barH);
                        Color fillColor = stale ? (ThemeManager.IsDark ? Color.FromArgb(104, 112, 128) : Color.FromArgb(176, 184, 198)) : stateColor;
                        using (GraphicsPath path = TrayContext.RoundedRect(fillRect, barH / 2f))
                        using (SolidBrush b = new SolidBrush(fillColor)) g.FillPath(b, path);
                    }
                }

                private Color StatusColor(int shown)
                {
                    if (reading.Status == DeviceStatus.Charging) return ChargingColor;
                    if (reading.Status == DeviceStatus.Unreachable) return UiColors.Warning;
                    if (reading.Status == DeviceStatus.Asleep || reading.Status == DeviceStatus.PoweredOff ||
                        reading.Status == DeviceStatus.Disconnected || reading.Status == DeviceStatus.DongleMissing) return TextSub;
                    if (shown >= 0 && shown <= 20) return LowColor;
                    return UiColors.Normal;
                }

                private string Describe(BatteryReading r)
                {
                    if (r.Status == DeviceStatus.Asleep) return "已休眠 · 上次读数 " + r.LastUpdated.ToString("HH:mm");
                    if (r.Status == DeviceStatus.PoweredOff) return "设备已关机";
                    if (r.Status == DeviceStatus.Disconnected) return "设备已断开";
                    if (r.Status == DeviceStatus.DongleMissing) return "接收器已拔出";
                    if (r.Status == DeviceStatus.Unreachable) return string.IsNullOrEmpty(r.ErrorMessage) ? "读取异常" : r.ErrorMessage;
                    string via = ConnectionText(r.Connection);
                    if (r.Status == DeviceStatus.Full) return "已充满 · " + via;
                    if (r.Status == DeviceStatus.Charging) return "充电中 · " + via;
                    return via;
                }

                private static string ConnectionText(ConnectionType connection)
                {
                    if (connection == ConnectionType.UsbCable) return "USB 有线";
                    if (connection == ConnectionType.Bluetooth) return "蓝牙";
                    if (connection == ConnectionType.Wireless24GHz) return "2.4GHz 无线";
                    return "连接方式未知";
                }

                private static void DevicePalette(DeviceKind kind, out Color tint, out Color accent)
                {
                    Color baseColor;
                    if (kind == DeviceKind.Headset) baseColor = Color.FromArgb(94, 92, 230);
                    else if (kind == DeviceKind.Keyboard) baseColor = Color.FromArgb(230, 145, 40);
                    else if (kind == DeviceKind.Controller) baseColor = Color.FromArgb(0, 150, 136);
                    else baseColor = Color.FromArgb(0, 122, 255);

                    if (ThemeManager.IsDark)
                    {
                        accent = Mix(baseColor, Color.White, 0.34f);
                        tint = Mix(baseColor, Color.FromArgb(40, 44, 54), 0.74f);
                    }
                    else
                    {
                        accent = baseColor;
                        tint = Mix(baseColor, Color.White, 0.86f);
                    }
                }

                // Lucide 风格线稿：16×16 设计网格、1.4 线宽
                internal static void DrawDeviceGlyph(Graphics g, Rectangle slot, DeviceKind kind, Color color)
                {
                    float size = TrayContext.S(18f);
                    float left = slot.X + (slot.Width - size) / 2f;
                    float top = slot.Y + (slot.Height - size) / 2f;
                    GraphicsState state = g.Save();
                    g.TranslateTransform(left, top);
                    g.ScaleTransform(size / 16f, size / 16f);
                    using (Pen pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        if (kind == DeviceKind.Headset)
                        {
                            g.DrawArc(pen, 3.2f, 2.8f, 9.6f, 9.6f, 180f, 180f);
                            using (GraphicsPath cup = TrayContext.RoundedRect(new RectangleF(2.2f, 8.2f, 2.8f, 5.0f), 1.3f)) g.DrawPath(pen, cup);
                            using (GraphicsPath cup = TrayContext.RoundedRect(new RectangleF(11f, 8.2f, 2.8f, 5.0f), 1.3f)) g.DrawPath(pen, cup);
                        }
                        else if (kind == DeviceKind.Keyboard)
                        {
                            using (GraphicsPath body = TrayContext.RoundedRect(new RectangleF(1.8f, 4.2f, 12.4f, 7.6f), 1.8f)) g.DrawPath(pen, body);
                            g.DrawLine(pen, 4.2f, 7f, 11.8f, 7f);
                            g.DrawLine(pen, 4.2f, 9.4f, 8.8f, 9.4f);
                        }
                        else if (kind == DeviceKind.Controller)
                        {
                            using (GraphicsPath body = TrayContext.RoundedRect(new RectangleF(1.8f, 5.0f, 12.4f, 6.4f), 3.0f)) g.DrawPath(pen, body);
                            g.DrawArc(pen, 3.0f, 6.2f, 2.2f, 2.2f, 0f, 360f);
                            g.DrawArc(pen, 10.8f, 6.2f, 2.2f, 2.2f, 0f, 360f);
                        }
                        else
                        {
                            using (GraphicsPath body = TrayContext.RoundedRect(new RectangleF(4.4f, 1.8f, 7.2f, 12.4f), 3.2f)) g.DrawPath(pen, body);
                            g.DrawLine(pen, 8f, 2.6f, 8f, 6.4f);
                        }
                    }
                    g.Restore(state);
                }
            }

            // 开机自启动卡片
            private sealed class AutoStartRow : Control
            {
                private readonly bool enabled;
                private bool hovered;

                public AutoStartRow(bool enabled)
                {
                    this.enabled = enabled;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Cursor = Cursors.Hand;
                    Font = FontName;
                    AccessibleName = "开机自动启动";
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(15f), hovered ? UiColors.Hover : Card, CardBorder);

                    DrawRowGlyph(g, new Rectangle(TrayContext.S(14), 0, TrayContext.S(20), Height), RowGlyph.Power, TextMain);
                    TextRenderer.DrawText(g, "开机自动启动", FontName,
                        new Rectangle(TrayContext.S(46), 0, Width - TrayContext.S(120), Height), TextMain,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

                    DrawToggle(g, Width - TrayContext.S(16) - TrayContext.S(42), (Height - TrayContext.S(24)) / 2, enabled);
                }

                protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
            }

            // 设置页通用：标题 + 说明
            private static void DrawRowText(Graphics g, string title, string caption, int left, int width)
            {
                int baselineY = BaselineForCenteredLine(g, FontName, TrayContext.S(8), TrayContext.S(22));
                DrawOnBaseline(g, title, FontName, left, width, baselineY, TextMain, TextFormatFlags.Left);
                if (!string.IsNullOrEmpty(caption))
                    TextRenderer.DrawText(g, caption, FontCaption,
                        new Rectangle(left, TrayContext.S(30), width, TrayContext.S(18)), TextSub,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }

            private sealed class PopupToggleRow : Control
            {
                private readonly string title;
                private readonly string caption;
                private bool state;
                private readonly Action<bool> onChanged;
                private bool hovered;

                public PopupToggleRow(string title, string caption, bool state, Action<bool> onChanged)
                {
                    this.title = title;
                    this.caption = caption;
                    this.state = state;
                    this.onChanged = onChanged;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Cursor = Cursors.Hand;
                    Font = FontName;
                    AccessibleName = title;
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(15f), hovered ? UiColors.Hover : Card, CardBorder);
                    int left = TrayContext.S(16);
                    DrawRowText(g, title, caption, left, Width - left * 2 - TrayContext.S(56));
                    DrawToggle(g, Width - TrayContext.S(16) - TrayContext.S(42), (Height - TrayContext.S(24)) / 2, state);
                }

                protected override void OnClick(EventArgs e)
                {
                    state = !state;
                    Invalidate();
                    if (onChanged != null) onChanged(state); // 回调可能重建面板，放在 Invalidate 之后
                    base.OnClick(e);
                }

                protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
            }

            private sealed class PopupStepperRow : Control
            {
                private readonly string title;
                private readonly string caption;
                private string valueText;
                private readonly Action<int> onStep;
                private int hoverZone;

                public PopupStepperRow(string title, string caption, string valueText, Action<int> onStep)
                {
                    this.title = title;
                    this.caption = caption;
                    this.valueText = valueText;
                    this.onStep = onStep;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Cursor = Cursors.Hand;
                    Font = FontName;
                    AccessibleName = title;
                }

                public void SetValueText(string text)
                {
                    valueText = text;
                    Invalidate();
                }

                private int StepSize { get { return TrayContext.S(26); } }

                private Rectangle MinusRect()
                {
                    return new Rectangle(Width - TrayContext.S(16) - StepSize * 2 - TrayContext.S(64),
                        (Height - StepSize) / 2, StepSize, StepSize);
                }

                private Rectangle PlusRect()
                {
                    return new Rectangle(Width - TrayContext.S(16) - StepSize,
                        (Height - StepSize) / 2, StepSize, StepSize);
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(15f), hoverZone != 0 ? UiColors.Hover : Card, CardBorder);
                    int left = TrayContext.S(16);
                    DrawRowText(g, title, caption, left, Width - left * 2 - (StepSize * 2 + TrayContext.S(64)) - TrayContext.S(12));

                    DrawStepButton(g, MinusRect(), hoverZone == 1, true);
                    DrawStepButton(g, PlusRect(), hoverZone == 2, false);
                    TextRenderer.DrawText(g, valueText, FontName,
                        new Rectangle(MinusRect().Right, 0, TrayContext.S(64), Height), TextMain,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                }

                private static void DrawStepButton(Graphics g, Rectangle r, bool hovered, bool minus)
                {
                    using (GraphicsPath path = TrayContext.RoundedRect(r, TrayContext.S(8f)))
                    using (SolidBrush b = new SolidBrush(hovered ? UiColors.Hover : Track)) g.FillPath(b, path);
                    using (Pen pen = new Pen(TextMain, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                        int d = TrayContext.S(5);
                        g.DrawLine(pen, cx - d, cy, cx + d, cy);
                        if (!minus) g.DrawLine(pen, cx, cy - d, cx, cy + d);
                    }
                }

                protected override void OnMouseDown(MouseEventArgs e)
                {
                    base.OnMouseDown(e);
                    int zone = MinusRect().Contains(e.Location) ? 1 : PlusRect().Contains(e.Location) ? 2 : 0;
                    if (zone == 0) return;
                    Invalidate();
                    if (onStep != null) onStep(zone == 1 ? -1 : 1); // 回调可能重建面板
                }

                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    int zone = MinusRect().Contains(e.Location) ? 1 : PlusRect().Contains(e.Location) ? 2 : 0;
                    if (zone != hoverZone) { hoverZone = zone; Invalidate(); }
                }

                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverZone = 0; Invalidate(); }
            }

            private sealed class PopupSegmentRow : Control
            {
                private readonly string title;
                private readonly string[] options;
                private int index;
                private readonly Action<int> onSelect;
                private int hoverIndex = -1;

                public PopupSegmentRow(string title, string[] options, int index, Action<int> onSelect)
                {
                    this.title = title;
                    this.options = options;
                    this.index = index;
                    this.onSelect = onSelect;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Cursor = Cursors.Hand;
                    Font = FontName;
                    AccessibleName = title;
                }

                private Rectangle[] SegmentRects()
                {
                    Rectangle[] rects = new Rectangle[options.Length];
                    int h = TrayContext.S(26);
                    int x = Width - TrayContext.S(16);
                    for (int i = options.Length - 1; i >= 0; i--)
                    {
                        int w = TextRenderer.MeasureText(options[i], FontChip).Width + TrayContext.S(20);
                        x -= w;
                        rects[i] = new Rectangle(x, (Height - h) / 2, w, h);
                        x -= TrayContext.S(6);
                    }
                    return rects;
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(15f), Card, CardBorder);
                    int left = TrayContext.S(16);
                    Rectangle[] rects = SegmentRects();
                    DrawRowText(g, title, null, left, rects[0].X - left - TrayContext.S(12));

                    for (int i = 0; i < options.Length; i++)
                    {
                        bool selected = i == index;
                        Color fill = selected ? UiColors.Brand : (hoverIndex == i ? UiColors.Hover : Track);
                        Color ink = selected ? Color.White : (hoverIndex == i ? TextMain : TextSub);
                        using (GraphicsPath path = TrayContext.RoundedRect(rects[i], rects[i].Height / 2f))
                        using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
                        if (!selected)
                        {
                            using (Pen pen = new Pen(CardBorder, 1f))
                            using (GraphicsPath path = TrayContext.RoundedRect(rects[i], rects[i].Height / 2f)) g.DrawPath(pen, path);
                        }
                        TextRenderer.DrawText(g, options[i], FontChip, rects[i], ink,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                }

                protected override void OnMouseDown(MouseEventArgs e)
                {
                    base.OnMouseDown(e);
                    Rectangle[] rects = SegmentRects();
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (!rects[i].Contains(e.Location)) continue;
                        index = i;
                        Invalidate();
                        if (onSelect != null) onSelect(i); // 回调可能重建面板
                        return;
                    }
                }

                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    Rectangle[] rects = SegmentRects();
                    int hover = -1;
                    for (int i = 0; i < rects.Length; i++) if (rects[i].Contains(e.Location)) hover = i;
                    if (hover != hoverIndex) { hoverIndex = hover; Invalidate(); }
                }

                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverIndex = -1; Invalidate(); }
            }

            // 底部工具条按钮：图标 + 文字居中；文字为空时只画图标（如设置齿轮）
            private sealed class PopupFooterButton : Control
            {
                private readonly RowGlyph glyph;
                private readonly bool danger;
                private bool hovered;

                public PopupFooterButton(string text, RowGlyph glyph, bool danger)
                {
                    Text = text;
                    this.glyph = glyph;
                    this.danger = danger;
                    SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                           ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                    BackColor = Bg;
                    Cursor = Cursors.Hand;
                    Font = FontName;
                    AccessibleName = text;
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    base.OnPaint(e);
                    Graphics g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;

                    Color fill = hovered ? (danger ? DangerFill() : UiColors.Hover) : Card;
                    Color border = CardBorder;
                    PaintCard(g, new RectangleF(0, 0, Width, Height), TrayContext.S(12f), fill, border);

                    Color ink = danger ? DangerInk() : TextMain;
                    Size textSize = string.IsNullOrEmpty(Text) ? Size.Empty : TextRenderer.MeasureText(Text, FontName);
                    int iconSize = TrayContext.S(16);
                    int gap = TrayContext.S(8);
                    int total = iconSize + (textSize.Width > 0 ? gap + textSize.Width : 0);
                    int startX = Math.Max(TrayContext.S(6), (Width - total) / 2);
                    DrawRowGlyph(g, new Rectangle(startX, 0, iconSize, Height), glyph, ink);
                    if (textSize.Width > 0)
                    {
                        TextRenderer.DrawText(g, Text, FontName,
                            new Rectangle(startX + iconSize + gap, 0, textSize.Width + TrayContext.S(4), Height), ink,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                }

                protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
                protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
            }
        }

#if POWERHUB_PREVIEW
        internal void PreviewToFile(string file, string mode)
        {
            System.Threading.Thread.Sleep(1800);
            TogglePopupMenu();
            if (popupForm == null || popupForm.IsDisposed) Environment.Exit(1);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            popupForm.Location = new Point(wa.Left + 120, wa.Top + 120);
            for (int i = 0; i < 60; i++) // 泵消息直到淡入动画结束，否则截到半透明画面
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(16);
            }
            if (string.Equals(mode, "settings", StringComparison.OrdinalIgnoreCase))
            {
                popupForm.BuildSettingsView();
                for (int i = 0; i < 20; i++)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(16);
                }
            }
            Capture(file);
            if (string.Equals(mode, "anim", StringComparison.OrdinalIgnoreCase) && deviceManager != null)
            {
                List<BatteryReading> changed = deviceManager.Snapshot();
                foreach (BatteryReading r in changed)
                {
                    if (r.BatteryPercent.HasValue) r.BatteryPercent = 85;
                }
                popupForm.UpdateDeviceReadings(changed);
                for (int i = 0; i < 5; i++) // 截在缓动中途
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(16);
                }
                Capture(file.Replace(".png", "") + "_anim.png");
                for (int i = 0; i < 40; i++) // 等缓动结束
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(16);
                }
                Capture(file.Replace(".png", "") + "_anim_end.png");
            }
            Environment.Exit(0);
        }

        private void Capture(string file)
        {
            using (Bitmap bmp = new Bitmap(popupForm.Width, popupForm.Height))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(popupForm.Left, popupForm.Top, 0, 0, bmp.Size);
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
#endif

        // 只收消息、永不显示的窗体
        private sealed class OwnerForm : Form
        {
            private readonly Action onTaskbarCreated;
            private readonly uint taskbarCreatedMessage;

            public OwnerForm(Action onTaskbarCreated)
            {
                this.onTaskbarCreated = onTaskbarCreated;
                taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                Opacity = 0D;
            }

            protected override void WndProc(ref Message m)
            {
                if (taskbarCreatedMessage != 0 && (uint)m.Msg == taskbarCreatedMessage && onTaskbarCreated != null)
                    onTaskbarCreated();
                base.WndProc(ref m);
            }
        }
    }
}
