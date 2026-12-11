using System;
using PowerHUB.Core;

namespace PowerHUB.Devices
{
    internal sealed class AtkBatteryProvider : IBatteryProvider
    {
        public string Name { get { return "ATK"; } }

        public bool CanHandle(HidCollectionInfo collection)
        {
            if (collection == null || collection.VendorId != 0x373B) return false;
            if (collection.ProductId != 0x1262 && collection.ProductId != 0x12D4 && collection.ProductId != 0x12D6) return false;
            return collection.UsagePage == 0xFF90 && collection.Usage == 0x0001 &&
                   collection.InputReportLength == 64 && collection.OutputReportLength == 64;
        }

        public BatteryReading Query(HidCollectionInfo collection)
        {
            BatteryReading reading = CreateReading(collection);
            HidDevice writer = HidDevice.Open(collection.Path,
                NativeHid.GENERIC_READ | NativeHid.GENERIC_WRITE, true);
            HidDevice reader = HidDevice.Open(collection.Path, NativeHid.GENERIC_READ, true);
            if (writer == null || writer.IsInvalid || reader == null || reader.IsInvalid)
            {
                if (writer != null) writer.Dispose();
                if (reader != null) reader.Dispose();
                reading.Status = DeviceStatus.Unreachable;
                reading.ErrorMessage = "无法打开 ATK HID 集合";
                return reading;
            }

            try
            {
                reader.Flush();
                byte[] request = new byte[collection.OutputReportLength];
                request[0] = 0x55;
                request[1] = 0x65;
                request[2] = 0x01;
                if (!writer.WriteReport(request, 500))
                {
                    reading.Status = DeviceStatus.Unreachable;
                    reading.ErrorMessage = "ATK 请求写入失败";
                    return reading;
                }

                long deadline = Environment.TickCount + 1200;
                byte[] buffer = new byte[collection.InputReportLength];
                while (true)
                {
                    int remaining = (int)(deadline - Environment.TickCount);
                    if (remaining <= 0) break;
                    int count = reader.ReadReport(buffer, remaining);
                    if (count < 0)
                    {
                        reading.Status = DeviceStatus.Unreachable;
                        reading.ErrorMessage = "ATK 输入报告读取失败";
                        return reading;
                    }
                    if (count == 0) continue;
                    if (buffer[0] != 0x55) continue;
                    if (buffer[1] == 0x0A && count >= 2)
                    {
                        reading.Status = DeviceStatus.PoweredOff;
                        reading.IsFresh = false;
                        return reading;
                    }
                    if (buffer[1] != 0x65 || count < 4) continue;

                    int level = buffer[2];
                    int state = buffer[3];
                    if (state == 0x1A)
                    {
                        reading.Status = DeviceStatus.Disconnected;
                        reading.IsFresh = false;
                        return reading;
                    }
                    if (level > 100) continue;
                    if (state == 0x02) reading.Status = DeviceStatus.Active;
                    else if (state == 0x03) reading.Status = DeviceStatus.Charging;
                    else if (state == 0x04) reading.Status = DeviceStatus.Full;
                    else continue;

                    reading.BatteryPercent = state == 0x04 && level == 0 ? 100 : level;
                    reading.IsFresh = true;
                    return reading;
                }

                reading.Status = DeviceStatus.Unreachable;
                reading.ErrorMessage = "ATK 未返回有效电量报告";
                return reading;
            }
            finally
            {
                reader.Dispose();
                writer.Dispose();
            }
        }

        private static BatteryReading CreateReading(HidCollectionInfo collection)
        {
            BatteryReading r = new BatteryReading();
            r.DeviceId = "atk:" + (string.IsNullOrEmpty(collection.InstanceId) ? collection.Path : collection.InstanceId);
            r.DeviceName = string.IsNullOrEmpty(collection.ProductName) ? "ATK 耳机" : collection.ProductName;
            r.DeviceType = DeviceKind.Headset;
            r.Connection = ConnectionType.Wireless24GHz;
            return r;
        }
    }
}
