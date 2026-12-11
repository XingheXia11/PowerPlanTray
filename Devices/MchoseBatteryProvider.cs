using System;
using System.Threading;
using PowerHUB.Core;

namespace PowerHUB.Devices
{
    internal sealed class MchoseBatteryProvider : IBatteryProvider
    {
        public string Name { get { return "MCHOSE"; } }

        public bool CanHandle(HidCollectionInfo collection)
        {
            return collection != null && collection.VendorId == 0x5253 &&
                   collection.UsagePage == 0xFF01 && collection.Usage == 0x0001 &&
                   collection.FeatureReportLength >= 65;
        }

        public BatteryReading Query(HidCollectionInfo collection)
        {
            BatteryReading reading = CreateReading(collection);
            HidDevice device = HidDevice.Open(collection.Path, 0, false);
            if (device == null || device.IsInvalid)
            {
                if (device != null) device.Dispose();
                reading.Status = DeviceStatus.Unreachable;
                reading.ErrorMessage = "无法打开 MCHOSE HID 集合";
                return reading;
            }

            try
            {
                byte[] reports = { 0x12, 0x11 };
                foreach (byte reportId in reports)
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        if (attempt > 0) Thread.Sleep(80);
                        byte[] request = new byte[collection.FeatureReportLength];
                        for (int i = 0; i < request.Length; i++) request[i] = 0xFF;
                        request[0] = reportId;
                        request[1] = 0x06 ^ 0xFF;
                        if (!device.SetFeature(request)) break;
                        Thread.Sleep(110);

                        byte[] reply = device.GetFeature(reportId, collection.FeatureReportLength);
                        if (reply == null) continue;
                        int parsed = ParseReply(reply, collection.VendorId, out reading.BatteryPercent, out reading.Status, out reading.Connection);
                        if (parsed > 0)
                        {
                            reading.IsFresh = true;
                            return reading;
                        }
                        if (parsed == 0)
                        {
                            reading.Status = DeviceStatus.Asleep;
                            reading.IsFresh = false;
                            return reading;
                        }
                    }
                }
                reading.Status = DeviceStatus.Unreachable;
                reading.ErrorMessage = "MCHOSE 未返回有效电量报告";
                return reading;
            }
            finally
            {
                device.Dispose();
            }
        }

        private static BatteryReading CreateReading(HidCollectionInfo collection)
        {
            BatteryReading r = new BatteryReading();
            r.DeviceId = "mchose:" + GetIdentity(collection);
            r.DeviceName = string.IsNullOrEmpty(collection.ProductName) ? "MCHOSE 鼠标" : collection.ProductName;
            r.DeviceType = DeviceKind.Mouse;
            r.Connection = ConnectionType.Wireless24GHz;
            return r;
        }

        internal static string GetIdentity(HidCollectionInfo collection)
        {
            return string.IsNullOrEmpty(collection.InstanceId) ? collection.Path : collection.InstanceId;
        }

        // 1=有效读数，0=空负载（休眠），-1=不是有效回复。
        private static int ParseReply(byte[] reply, ushort expectedVid, out int? percent, out DeviceStatus status, out ConnectionType connection)
        {
            percent = null;
            status = DeviceStatus.Unknown;
            connection = ConnectionType.Wireless24GHz;
            if (reply == null || reply.Length < 13) return -1;
            if (reply[1] != (0x06 ^ 0xFF)) return -1;

            byte[] payload = new byte[11];
            bool allZero = true;
            for (int i = 0; i < payload.Length; i++)
            {
                payload[i] = (byte)(reply[2 + i] ^ 0xFF);
                if (payload[i] != 0) allZero = false;
            }
            if (allZero) return 0;

            ushort pairedVid = (ushort)(payload[0] | (payload[1] << 8));
            if (pairedVid != expectedVid && !(expectedVid == 0x5253 && pairedVid == 0x3837)) return -1;
            if (payload[9] > 100) return -1;

            percent = payload[9];
            bool charging = payload[10] != 0;
            status = charging ? DeviceStatus.Charging : DeviceStatus.Active;
            connection = payload[8] == 0 && charging ? ConnectionType.UsbCable : ConnectionType.Wireless24GHz;
            return 1;
        }
    }
}
