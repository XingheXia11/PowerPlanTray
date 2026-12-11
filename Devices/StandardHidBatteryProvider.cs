using System;
using PowerHUB.Core;

namespace PowerHUB.Devices
{
    // 只读实现：只被动读取输入报告，不发送任何 feature/output 报告，不打扰未知设备。
    // 仅处理在描述符里显式声明 Battery Strength（Usage Page 0x06 / Usage 0x20）的集合。
    internal sealed class StandardHidBatteryProvider : IBatteryProvider
    {
        private const ushort UsagePageGenericDesktop = 0x06;
        private const ushort UsageBatteryStrength = 0x20;

        public string Name { get { return "Standard"; } }

        public bool CanHandle(HidCollectionInfo collection)
        {
            return collection != null && collection.HasBatteryStrength;
        }

        public BatteryReading Query(HidCollectionInfo collection)
        {
            BatteryReading reading = CreateReading(collection);
            HidDevice device = HidDevice.Open(collection.Path, NativeHid.GENERIC_READ, true);
            if (device == null || device.IsInvalid)
            {
                if (device != null) device.Dispose();
                reading.Status = DeviceStatus.Unreachable;
                reading.ErrorMessage = "无法以只读方式打开 HID 集合";
                return reading;
            }

            try
            {
                IntPtr preparsed;
                if (!NativeHid.HidD_GetPreparsedData(device.Handle, out preparsed))
                {
                    reading.Status = DeviceStatus.Unreachable;
                    reading.ErrorMessage = "无法读取 HID 描述符";
                    return reading;
                }
                try
                {
                    HidBatteryCap cap;
                    if (!HidCapsReader.TryFindBatteryStrength(preparsed, out cap))
                    {
                        reading.Status = DeviceStatus.Unknown;
                        reading.ErrorMessage = "设备未声明标准电量字段";
                        return reading;
                    }

                    byte[] buffer = new byte[Math.Max(collection.InputReportLength, (ushort)2)];
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        int read = device.ReadReport(buffer, 400);
                        if (read <= 0) continue;
                        uint value;
                        int status = NativeHid.HidP_GetUsageValue(HidPReportType.Input, UsagePageGenericDesktop,
                            cap.LinkCollection, UsageBatteryStrength, out value, preparsed, buffer, read);
                        if (status != NativeHid.HIDP_STATUS_SUCCESS) continue;
                        int percent = ToPercent(value, cap);
                        if (percent < 0) continue;
                        reading.BatteryPercent = percent;
                        reading.Status = DeviceStatus.Active;
                        reading.IsFresh = true;
                        return reading;
                    }
                    reading.Status = DeviceStatus.Unreachable;
                    reading.ErrorMessage = "未收到包含电量的输入报告";
                    return reading;
                }
                finally
                {
                    NativeHid.HidD_FreePreparsedData(preparsed);
                }
            }
            finally
            {
                device.Dispose();
            }
        }

        private static BatteryReading CreateReading(HidCollectionInfo collection)
        {
            BatteryReading r = new BatteryReading();
            r.DeviceId = "std:" + (string.IsNullOrEmpty(collection.InstanceId) ? collection.Path : collection.InstanceId);
            r.DeviceName = string.IsNullOrEmpty(collection.ProductName) ? "HID 设备" : collection.ProductName;
            r.DeviceType = InferKind(collection);
            r.Connection = ConnectionType.Unknown;
            return r;
        }

        private static int ToPercent(uint raw, HidBatteryCap cap)
        {
            long value = raw;
            if (cap.LogicalMax <= 100 && cap.LogicalMin == 0)
                return value < 0 ? -1 : (int)Math.Min(100L, value);
            if (cap.LogicalMax <= cap.LogicalMin) return -1;
            double scaled = (value - cap.LogicalMin) * 100.0 / (cap.LogicalMax - cap.LogicalMin);
            int percent = (int)Math.Round(scaled);
            if (percent < 0) return 0;
            if (percent > 100) return 100;
            return percent;
        }

        private static DeviceKind InferKind(HidCollectionInfo collection)
        {
            if (collection.UsagePage == 0x01)
            {
                if (collection.Usage == 0x02) return DeviceKind.Mouse;
                if (collection.Usage == 0x06 || collection.Usage == 0x07) return DeviceKind.Keyboard;
                if (collection.Usage == 0x04 || collection.Usage == 0x05) return DeviceKind.Controller;
            }
            string name = (collection.ProductName ?? "").ToLowerInvariant();
            if (name.Contains("mouse") || name.Contains("鼠标")) return DeviceKind.Mouse;
            if (name.Contains("keyboard") || name.Contains("键盘")) return DeviceKind.Keyboard;
            if (name.Contains("headset") || name.Contains("headphone") || name.Contains("耳机")) return DeviceKind.Headset;
            if (name.Contains("controller") || name.Contains("gamepad") || name.Contains("手柄")) return DeviceKind.Controller;
            return DeviceKind.Other;
        }
    }
}
