using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

// 只读探针：枚举本机 HID 集合，打印输入值 cap 的原始字节，
// 用来确认 HIDP_VALUE_CAPS 的真实布局以及哪些设备声明了 Battery Strength。
internal static class HidCapsProbe
{
    private const int HIDP_STATUS_SUCCESS = 0x00110000;
    private static readonly IntPtr INVALID = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        internal int cbSize;
        internal Guid InterfaceClassGuid;
        internal int Flags;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        internal int cbSize;
        internal Guid ClassGuid;
        internal int DevInst;
        internal IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        internal int Size;
        internal ushort VendorID;
        internal ushort ProductID;
        internal ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        internal ushort Usage;
        internal ushort UsagePage;
        internal ushort InputReportByteLength;
        internal ushort OutputReportByteLength;
        internal ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        internal ushort[] Reserved;
        internal ushort NumberLinkCollectionNodes;
        internal ushort NumberInputButtonCaps;
        internal ushort NumberInputValueCaps;
        internal ushort NumberInputDataIndices;
        internal ushort NumberOutputButtonCaps;
        internal ushort NumberOutputValueCaps;
        internal ushort NumberOutputDataIndices;
        internal ushort NumberFeatureButtonCaps;
        internal ushort NumberFeatureValueCaps;
        internal ushort NumberFeatureDataIndices;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr d, ref Guid g, uint i, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, int size, out int required, ref SP_DEVINFO_DATA info);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr p);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(IntPtr h, StringBuilder b, int len);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS c);

    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(int reportType, IntPtr caps, ref ushort len, IntPtr p);

    [DllImport("hid.dll")]
    private static extern int HidP_GetSpecificValueCaps(int reportType, ushort usagePage, ushort linkCollection, ushort usage, IntPtr caps, ref ushort len, IntPtr p);

    private static int Main(string[] args)
    {
        Guid g = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x02 | 0x10);
        if (set == INVALID) { Console.WriteLine("SetupDiGetClassDevs failed"); return 1; }

        int found = 0;
        try
        {
            SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA();
            did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
            SP_DEVINFO_DATA info = new SP_DEVINFO_DATA();
            info.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));

            for (uint i = 0; ; i++)
            {
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref did)) break;

                int required;
                SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out required, ref info);
                if (required <= 0) continue;
                IntPtr detail = Marshal.AllocHGlobal(required);
                string path;
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref did, detail, required, out required, ref info)) continue;
                    path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                }
                finally { Marshal.FreeHGlobal(detail); }

                IntPtr h = CreateFile(path, 0, 0x01 | 0x02, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h == INVALID) continue;
                try
                {
                    HIDD_ATTRIBUTES attrs = new HIDD_ATTRIBUTES();
                    attrs.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                    if (!HidD_GetAttributes(h, ref attrs)) continue;

                    StringBuilder product = new StringBuilder(256);
                    HidD_GetProductString(h, product, product.Capacity);

                    IntPtr preparsed;
                    if (!HidD_GetPreparsedData(h, out preparsed)) continue;
                    try
                    {
                        HIDP_CAPS caps = new HIDP_CAPS();
                        caps.Reserved = new ushort[17];
                        if (HidP_GetCaps(preparsed, ref caps) != HIDP_STATUS_SUCCESS) continue;

                        found++;
                        Console.WriteLine("=== {0:X4}:{1:X4} usage {2:X4}:{3:X4} in={4} valueCaps={5} \"{6}\"",
                            attrs.VendorID, attrs.ProductID, caps.UsagePage, caps.Usage,
                            caps.InputReportByteLength, caps.NumberInputValueCaps, product.ToString());

                        DumpCaps("all-input", preparsed, caps.NumberInputValueCaps, false);
                        DumpCaps("battery", preparsed, caps.NumberInputValueCaps, true);
                    }
                    finally { HidD_FreePreparsedData(preparsed); }
                }
                finally { CloseHandle(h); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }

        Console.WriteLine("collections=" + found);
        return 0;
    }

    private static void DumpCaps(string label, IntPtr preparsed, ushort count, bool batteryOnly)
    {
        if (count == 0) return;
        int stride = 64;
        IntPtr buffer = Marshal.AllocHGlobal(stride * count);
        try
        {
            for (int i = 0; i < stride * count; i++) Marshal.WriteByte(buffer, i, 0);
            ushort length = count;
            int status = batteryOnly
                ? HidP_GetSpecificValueCaps(0, 0x06, 0xFFFF, 0x20, buffer, ref length, preparsed)
                : HidP_GetValueCaps(0, buffer, ref length, preparsed);
            Console.WriteLine("  [{0}] status=0x{1:X8} returned={2}", label, status, length);
            if (status != HIDP_STATUS_SUCCESS || length == 0) return;

            int dump = batteryOnly ? Math.Min((int)length, 2) : Math.Min((int)length, 4);
            for (int i = 0; i < dump; i++)
            {
                Console.WriteLine("    cap[{0}]", i);
                for (int row = 0; row < 5; row++)
                {
                    Console.WriteLine("      +{0,2}  {1}", row * 16, Hex(buffer, stride * i + row * 16, 16));
                }
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string Hex(IntPtr basePtr, int offset, int length)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(Marshal.ReadByte(basePtr, offset + i).ToString("X2"));
        }
        return sb.ToString();
    }
}
