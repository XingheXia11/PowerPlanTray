// 外设电量监控：直接读 2.4G 接收器的 HID 报告，不依赖厂商软件
//   * 迈从 MCHOSE 鼠标（接收器 VID 5253）：厂商集合 FF01:0001，65 字节 feature report，
//     report 0x12（备选 0x11），负载整体取反；电量在 payload[9]，充电位在 payload[10]。
//     协议来自 github.com/alexfrih/mchose-linux（从 M HUB 驱动还原）。
//   * ATK N9 V2 系列耳机（373B:1262 / 12D4 / 12D6）：厂商集合 FF90:0001，64 字节输入/输出报告，
//     写 [55 65 01]，回包 55 65 LL SS（LL 电量，SS：02 电池 / 03 充电 / 04 满电 / 1A 断开 / 55 0A 关机）。
//     协议来自 HeadsetControl / BrimDeck。
// 实测注意：ATK 接收器的输入报告只从「只读句柄」送达，读写句柄收不到，必须双句柄。

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PowerPlanTray
{
    internal enum DeviceKind
    {
        Mouse,
        Headset,
        Keyboard,
        Other
    }

    internal sealed class DeviceBatteryReading
    {
        public string Key = "";
        public string Name = "";
        public DeviceKind Kind = DeviceKind.Other;
        public int Percent = -1;
        public bool Charging;
        public bool Full;
        public bool Asleep;      // 接收器在，但设备休眠/关机：百分比是上一次读数
        public string Via = "";
        public DateTime LastSeen = DateTime.UtcNow;

        public DeviceBatteryReading Copy()
        {
            DeviceBatteryReading r = new DeviceBatteryReading();
            r.Key = Key; r.Name = Name; r.Kind = Kind; r.Percent = Percent;
            r.Charging = Charging; r.Full = Full; r.Asleep = Asleep;
            r.Via = Via; r.LastSeen = LastSeen;
            return r;
        }
    }

    internal sealed class BatteryMonitor : IDisposable
    {
        // 由每轮轮询重新枚举，保证接收器插拔后自动跟上
        private sealed class Coll
        {
            public string Path = "";
            public ushort Vid, Pid, Version;
            public ushort Page, Usage, InLen, OutLen, FeatLen;
            public string Product = "";
        }

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1;
        private const uint FILE_SHARE_WRITE = 2;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        private const uint DIGCF_PRESENT = 0x02;
        private const uint DIGCF_DEVICEINTERFACE = 0x10;
        private const int ERROR_NO_MORE_ITEMS = 259;
        private const int ERROR_IO_PENDING = 997;
        private const int HIDP_STATUS_SUCCESS = 0x00110000;
        private static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);
        private static readonly Guid GUID_DEVINTERFACE_HID = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OVERLAPPED
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public int Offset;
            public int OffsetHigh;
            public IntPtr hEvent;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, IntPtr DeviceInterfaceDetailData, int DeviceInterfaceDetailDataSize, out int RequiredSize, IntPtr DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetAttributes(IntPtr HidDeviceObject, ref HIDD_ATTRIBUTES Attributes);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetPreparsedData(IntPtr HidDeviceObject, out IntPtr PreparsedData);

        [DllImport("hid.dll")]
        private static extern bool HidD_FreePreparsedData(IntPtr PreparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr PreparsedData, ref HIDP_CAPS Capabilities);

        [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool HidD_GetProductString(IntPtr HidDeviceObject, StringBuilder Buffer, int BufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_SetFeature(IntPtr HidDeviceObject, byte[] ReportBuffer, int ReportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetFeature(IntPtr HidDeviceObject, byte[] ReportBuffer, int ReportBufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_FlushQueue(IntPtr HidDeviceObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string FileName, uint DesiredAccess, uint ShareMode, IntPtr SecurityAttributes, uint CreationDisposition, uint FlagsAndAttributes, IntPtr TemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(IntPtr hFile, byte[] Buffer, int NumberOfBytesToWrite, out int NumberOfBytesWritten, ref OVERLAPPED Overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(IntPtr hFile, byte[] Buffer, int NumberOfBytesToRead, out int NumberOfBytesRead, ref OVERLAPPED Overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint Milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(IntPtr hFile, ref OVERLAPPED Overlapped, out int lpNumberOfBytesTransferred, bool bWait);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(IntPtr hFile, IntPtr lpOverlapped);

        [DllImport("kernel32.dll")]
        private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, IntPtr lpName);

        private readonly int intervalMs;
        private readonly object gate = new object();
        private readonly Dictionary<string, DeviceBatteryReading> lastKnown = new Dictionary<string, DeviceBatteryReading>();
        private readonly ManualResetEvent wake = new ManualResetEvent(false);
        private Thread worker;
        private volatile bool stopping;
        private List<DeviceBatteryReading> snapshot = new List<DeviceBatteryReading>();

        public BatteryMonitor(int intervalMs)
        {
            this.intervalMs = Math.Max(5000, intervalMs);
        }

        // 电量快照（后台线程写入，UI 线程读取）
        public List<DeviceBatteryReading> Snapshot()
        {
            lock (gate)
            {
                List<DeviceBatteryReading> copy = new List<DeviceBatteryReading>(snapshot.Count);
                foreach (DeviceBatteryReading r in snapshot) copy.Add(r.Copy());
                return copy;
            }
        }

        public event EventHandler Updated;

        public void Start()
        {
            if (worker != null) return;
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Name = "BatteryMonitor";
            worker.Start();
        }

        public void RequestRefresh()
        {
            wake.Set();
        }

        public void Dispose()
        {
            stopping = true;
            wake.Set();
            Thread t = worker;
            if (t != null) { try { t.Join(3000); } catch { } }
            worker = null;
        }

        private void Loop()
        {
            while (!stopping)
            {
                try { PollOnce(); }
                catch { } // 设备热插拔/驱动异常不应终止监控线程
                if (stopping) break;
                RaiseUpdated();
                wake.WaitOne(intervalMs);
                wake.Reset();
            }
        }

        private void RaiseUpdated()
        {
            EventHandler h = Updated;
            if (h == null) return;
            try { h(this, EventArgs.Empty); }
            catch { }
        }

        // ---- 一轮轮询 ----

        private void PollOnce()
        {
            List<Coll> colls = EnumHid();
            Dictionary<string, DeviceBatteryReading> found = new Dictionary<string, DeviceBatteryReading>();
            HashSet<string> seen = new HashSet<string>();

            PollMchose(colls, found, seen);
            PollAtkHeadset(colls, found, seen);

            lock (gate)
            {
                DateTime now = DateTime.UtcNow;
                foreach (KeyValuePair<string, DeviceBatteryReading> kv in found)
                {
                    kv.Value.LastSeen = now;
                    lastKnown[kv.Key] = kv.Value;
                }

                List<string> drop = new List<string>();
                List<DeviceBatteryReading> list = new List<DeviceBatteryReading>();
                foreach (KeyValuePair<string, DeviceBatteryReading> kv in lastKnown)
                {
                    if (!seen.Contains(kv.Key)) { drop.Add(kv.Key); continue; } // 接收器已拔出
                    DeviceBatteryReading r = kv.Value.Copy();
                    r.Asleep = !found.ContainsKey(kv.Key); // 接收器在但设备休眠/关机
                    if (r.Asleep) r.Charging = false;
                    list.Add(r);
                }
                foreach (string k in drop) lastKnown.Remove(k);

                // 鼠标在前、耳机在后，与常见关注顺序一致
                list.Sort(delegate (DeviceBatteryReading a, DeviceBatteryReading b)
                {
                    int ra = a.Kind == DeviceKind.Mouse ? 0 : a.Kind == DeviceKind.Headset ? 1 : 2;
                    int rb = b.Kind == DeviceKind.Mouse ? 0 : b.Kind == DeviceKind.Headset ? 1 : 2;
                    return ra != rb ? ra - rb : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                });
                snapshot = list;
            }
        }

        // ---- HID 枚举 ----

        private static List<Coll> EnumHid()
        {
            List<Coll> list = new List<Coll>();
            Guid g = GUID_DEVINTERFACE_HID;
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID_HANDLE) return list;
            try
            {
                SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA();
                did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                for (uint i = 0; ; i++)
                {
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref did))
                    {
                        if (Marshal.GetLastWin32Error() == ERROR_NO_MORE_ITEMS) break;
                        break;
                    }
                    int need;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref did, buf, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        Coll c = ReadColl(path);
                        if (c != null) list.Add(c);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        private static Coll ReadColl(string path)
        {
            IntPtr h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == INVALID_HANDLE) return null;
            try
            {
                HIDD_ATTRIBUTES attrs = new HIDD_ATTRIBUTES();
                attrs.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                if (!HidD_GetAttributes(h, ref attrs)) return null;
                if (attrs.VendorID != 0x5253 && attrs.VendorID != 0x373B) return null; // 只关心这两家接收器

                IntPtr pp;
                if (!HidD_GetPreparsedData(h, out pp)) return null;
                HIDP_CAPS caps;
                try
                {
                    caps = new HIDP_CAPS();
                    caps.Reserved = new ushort[17];
                    if (HidP_GetCaps(pp, ref caps) != HIDP_STATUS_SUCCESS) return null;
                }
                finally { HidD_FreePreparsedData(pp); }

                StringBuilder sb = new StringBuilder(256);
                HidD_GetProductString(h, sb, sb.Capacity);

                Coll c = new Coll();
                c.Path = path;
                c.Vid = attrs.VendorID; c.Pid = attrs.ProductID; c.Version = attrs.VersionNumber;
                c.Page = caps.UsagePage; c.Usage = caps.Usage;
                c.InLen = caps.InputReportByteLength; c.OutLen = caps.OutputReportByteLength; c.FeatLen = caps.FeatureReportByteLength;
                c.Product = CleanName(sb.ToString());
                return c;
            }
            finally { CloseHandle(h); }
        }

        // 产品名去掉 " dongle/接收器" 后缀和首尾空白
        private static string CleanName(string name)
        {
            if (name == null) return "";
            string s = name.Trim();
            string[] suffixes = { " dongle", " Dongle", "接收器", " 接收器" };
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (string suf in suffixes)
                {
                    if (s.Length > suf.Length && s.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                    {
                        s = s.Substring(0, s.Length - suf.Length).TrimEnd();
                        changed = true;
                    }
                }
            }
            return s;
        }

        // ---- 迈从 MCHOSE（5253 接收器） ----

        private static void PollMchose(List<Coll> colls, Dictionary<string, DeviceBatteryReading> found, HashSet<string> seen)
        {
            foreach (Coll c in colls)
            {
                if (c.Vid != 0x5253) continue;
                if (!(c.Page == 0xFF01 && c.Usage == 0x0001 && c.FeatLen >= 65)) continue;

                string key = "mchose:" + c.Pid.ToString("X4");
                seen.Add(key);
                if (found.ContainsKey(key)) continue;

                int level;
                bool charging, asleep;
                if (!QueryMchose(c, out level, out charging, out asleep)) continue;
                if (asleep) continue; // 等设备之前读成功过才会进 lastKnown

                DeviceBatteryReading r = new DeviceBatteryReading();
                r.Key = key;
                r.Kind = DeviceKind.Mouse;
                r.Name = string.IsNullOrEmpty(c.Product) ? "MCHOSE 鼠标" : c.Product;
                r.Percent = level;
                r.Charging = charging;
                r.Via = charging ? "USB 线缆" : "2.4 GHz 接收器";
                found[key] = r;
            }
        }

        private static bool QueryMchose(Coll c, out int level, out bool charging, out bool asleep)
        {
            level = -1; charging = false; asleep = false;
            IntPtr h = CreateFile(c.Path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == INVALID_HANDLE) return false;
            try
            {
                byte[] reports = { 0x12, 0x11 }; // 个别接收器只在短报告 0x11 上应答
                foreach (byte report in reports)
                {
                    int state = -1;
                    for (int attempt = 0; attempt < 4 && state != 1; attempt++)
                    {
                        if (attempt > 0) Thread.Sleep(80);
                        byte[] req = new byte[c.FeatLen];
                        for (int i = 0; i < req.Length; i++) req[i] = 0xFF; // 命令负载整体取反后发送
                        req[0] = report;
                        req[1] = 0x06 ^ 0xFF;
                        if (!HidD_SetFeature(h, req, req.Length)) break;
                        Thread.Sleep(110);
                        byte[] r = new byte[c.FeatLen];
                        r[0] = report; // HidD_GetFeature 要求首字节带报告 ID
                        if (!HidD_GetFeature(h, r, r.Length)) continue;
                        int st = ParseMchose(r, c.Vid, out level, out charging);
                        if (st > state) state = st;
                    }
                    if (state >= 0)
                    {
                        asleep = state == 0;
                        return true;
                    }
                }
                return false;
            }
            finally { CloseHandle(h); }
        }

        // 1 = 有效读数，0 = 空负载（设备休眠），-1 = 不是该协议
        private static int ParseMchose(byte[] r, ushort vid, out int level, out bool charging)
        {
            level = -1; charging = false;
            if (r.Length < 13) return -1;
            if (r[1] != (0x06 ^ 0xFF)) return -1;

            byte[] p = new byte[11];
            bool allZero = true;
            for (int i = 0; i < 11; i++)
            {
                p[i] = (byte)(r[2 + i] ^ 0xFF);
                if (p[i] != 0) allZero = false;
            }
            if (allZero) return 0;

            ushort pairedVid = (ushort)(p[0] | (p[1] << 8));
            if (pairedVid != vid && !(vid == 0x5253 && pairedVid == 0x3837)) return -1;

            if (p[9] > 100) return -1;
            level = p[9];
            charging = p[10] != 0;
            return 1;
        }

        // ---- ATK N9 V2 耳机（373B:1262 / 12D4 / 12D6，HUB 5565 协议） ----

        private static void PollAtkHeadset(List<Coll> colls, Dictionary<string, DeviceBatteryReading> found, HashSet<string> seen)
        {
            foreach (Coll c in colls)
            {
                if (c.Vid != 0x373B) continue;
                if (c.Pid != 0x1262 && c.Pid != 0x12D4 && c.Pid != 0x12D6) continue;
                if (!(c.Page == 0xFF90 && c.Usage == 0x0001 && c.InLen == 64 && c.OutLen == 64)) continue;

                string key = "atk:" + c.Pid.ToString("X4");
                seen.Add(key);
                if (found.ContainsKey(key)) continue;

                int level, state;
                if (!QueryAtk(c, out level, out state)) continue;
                if (state != 0x02 && state != 0x03 && state != 0x04) continue; // 关机/断开只算“在”，沿用上次读数

                DeviceBatteryReading r = new DeviceBatteryReading();
                r.Key = key;
                r.Kind = DeviceKind.Headset;
                r.Name = string.IsNullOrEmpty(c.Product) ? "ATK 耳机" : c.Product;
                r.Full = state == 0x04;
                r.Charging = state == 0x03;
                r.Percent = r.Full ? (level > 0 && level <= 100 ? level : 100) : level;
                r.Via = "2.4 GHz 接收器";
                found[key] = r;
            }
        }

        private static bool QueryAtk(Coll c, out int level, out int state)
        {
            level = -1; state = -1;
            IntPtr w = CreateFile(c.Path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (w == INVALID_HANDLE) return false;
            IntPtr rd = CreateFile(c.Path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (rd == INVALID_HANDLE) { CloseHandle(w); return false; }
            try
            {
                HidD_FlushQueue(rd);
                byte[] req = new byte[c.OutLen];
                req[0] = 0x55; req[1] = 0x65; req[2] = 0x01;
                // 必须走 WriteFile（中断 OUT）；HidD_SetOutputReport 在这类接收器上不触发回复
                if (!WriteWithTimeout(w, req, 500)) return false;

                long end = Environment.TickCount + 1200;
                byte[] buf = new byte[c.InLen];
                while (true)
                {
                    int left = (int)(end - Environment.TickCount);
                    if (left <= 0) return false;
                    int n = ReadWithTimeout(rd, buf, left);
                    if (n == -2) return false;
                    if (n <= 0) continue;
                    if (buf[0] != 0x55) continue;
                    if (buf[1] == 0x65 && n >= 4)
                    {
                        level = buf[2];
                        state = buf[3];
                        return level >= 0 && level <= 100 || state == 0x1A;
                    }
                    if (buf[1] == 0x0A) { state = 0x0A; return true; } // 耳机已关机
                }
            }
            finally
            {
                CloseHandle(rd);
                CloseHandle(w);
            }
        }

        private static bool WriteWithTimeout(IntPtr h, byte[] buf, int timeoutMs)
        {
            OVERLAPPED ov = new OVERLAPPED();
            ov.hEvent = CreateEvent(IntPtr.Zero, true, false, IntPtr.Zero);
            int put;
            try
            {
                if (!WriteFile(h, buf, buf.Length, out put, ref ov))
                {
                    if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return false;
                    if (WaitForSingleObject(ov.hEvent, (uint)timeoutMs) != 0) { CancelIoEx(h, IntPtr.Zero); return false; }
                    if (!GetOverlappedResult(h, ref ov, out put, false)) return false;
                }
                return true;
            }
            finally { CloseHandle(ov.hEvent); }
        }

        // 返回读到的字节数，0 = 超时，-2 = 句柄错误
        private static int ReadWithTimeout(IntPtr h, byte[] buf, int timeoutMs)
        {
            OVERLAPPED ov = new OVERLAPPED();
            ov.hEvent = CreateEvent(IntPtr.Zero, true, false, IntPtr.Zero);
            int got;
            try
            {
                if (!ReadFile(h, buf, buf.Length, out got, ref ov))
                {
                    if (Marshal.GetLastWin32Error() != ERROR_IO_PENDING) return -2;
                    if (WaitForSingleObject(ov.hEvent, (uint)Math.Max(1, timeoutMs)) != 0)
                    {
                        CancelIoEx(h, IntPtr.Zero);
                        return 0;
                    }
                    if (!GetOverlappedResult(h, ref ov, out got, false)) return -2;
                }
                return got;
            }
            finally { CloseHandle(ov.hEvent); }
        }
    }
}
