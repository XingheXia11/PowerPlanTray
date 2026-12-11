using System;
using System.Runtime.InteropServices;

namespace PowerHUB.Devices
{
    internal sealed class HidBatteryCap
    {
        public byte ReportId;
        public ushort LinkCollection;
        public int LogicalMin;
        public int LogicalMax;
    }

    // HIDP_VALUE_CAPS 用实测偏移读取（本机验证 sizeof=72）：
    // UsagePage@0 ReportID@2 IsAlias@3 LinkCollection@6 BitSize@18 ReportCount@20
    // LogicalMin@40 LogicalMax@44 UsageMin@56 UsageMax@58
    // 不声明托管结构体，避免 marshaling 布局与真实结构不一致。
    internal static class HidCapsReader
    {
        private const int Stride = 72;
        private const int BufferStride = 128;
        private const ushort UsagePageGenericDesktop = 0x06;
        private const ushort UsageBatteryStrength = 0x20;

        public static bool TryFindBatteryStrength(IntPtr preparsed, out HidBatteryCap cap)
        {
            cap = null;
            if (preparsed == IntPtr.Zero) return false;

            NativeHid.HIDP_CAPS caps = new NativeHid.HIDP_CAPS();
            caps.Reserved = new ushort[17];
            if (NativeHid.HidP_GetCaps(preparsed, ref caps) != NativeHid.HIDP_STATUS_SUCCESS) return false;
            ushort count = caps.NumberInputValueCaps;
            if (count == 0) return false;

            IntPtr buffer = Marshal.AllocHGlobal(BufferStride * count);
            try
            {
                ushort length = count;
                if (NativeHid.HidP_GetValueCaps(HidPReportType.Input, buffer, ref length, preparsed) != NativeHid.HIDP_STATUS_SUCCESS)
                    return false;

                for (int i = 0; i < length; i++)
                {
                    IntPtr item = new IntPtr(buffer.ToInt64() + (long)BufferStride * i);
                    ushort bitSize = (ushort)Marshal.ReadInt16(item, 18);
                    ushort reportCount = (ushort)Marshal.ReadInt16(item, 20);
                    int logicalMin = Marshal.ReadInt32(item, 40);
                    int logicalMax = Marshal.ReadInt32(item, 44);
                    if (!LooksSane(bitSize, reportCount, logicalMin, logicalMax)) continue;

                    if (Marshal.ReadByte(item, 3) != 0) continue;
                    if ((ushort)Marshal.ReadInt16(item, 0) != UsagePageGenericDesktop) continue;

                    ushort usageMin = (ushort)Marshal.ReadInt16(item, 56);
                    ushort usageMax = (ushort)Marshal.ReadInt16(item, 58);
                    if (UsageBatteryStrength < usageMin || UsageBatteryStrength > usageMax) continue;

                    ushort linkCollection = (ushort)Marshal.ReadInt16(item, 6);
                    if (!Confirm(preparsed, linkCollection)) continue;

                    cap = new HidBatteryCap();
                    cap.ReportId = Marshal.ReadByte(item, 2);
                    cap.LinkCollection = linkCollection;
                    cap.LogicalMin = logicalMin;
                    cap.LogicalMax = logicalMax;
                    return true;
                }
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        // 让系统按 Usage 过滤一遍确认，避免我们读错偏移后误判设备支持标准电量。
        private static bool Confirm(IntPtr preparsed, ushort linkCollection)
        {
            IntPtr buffer = Marshal.AllocHGlobal(BufferStride);
            try
            {
                ushort length = 1;
                int status = NativeHid.HidP_GetSpecificValueCaps(HidPReportType.Input, UsagePageGenericDesktop,
                    linkCollection, UsageBatteryStrength, buffer, ref length, preparsed);
                return status == NativeHid.HIDP_STATUS_SUCCESS && length > 0;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static bool LooksSane(ushort bitSize, ushort reportCount, int logicalMin, int logicalMax)
        {
            if (bitSize == 0 || bitSize > 32) return false;
            if (reportCount == 0) return false;
            return logicalMax > logicalMin;
        }
    }
}
