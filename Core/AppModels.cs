using System;

namespace PowerHUB.Core
{
    public enum DeviceKind
    {
        Mouse,
        Headset,
        Keyboard,
        Controller,
        Other
    }

    public enum DeviceStatus
    {
        Unknown,
        Active,
        Charging,
        Full,
        Asleep,
        PoweredOff,
        Disconnected,
        Unreachable,
        DongleMissing
    }

    public enum ConnectionType
    {
        Unknown,
        Wireless24GHz,
        UsbCable,
        Bluetooth
    }

    public sealed class BatteryReading
    {
        public string DeviceId = "";
        public string DeviceName = "";
        public DeviceKind DeviceType = DeviceKind.Other;
        public int? BatteryPercent;
        public DeviceStatus Status = DeviceStatus.Unknown;
        public ConnectionType Connection = ConnectionType.Unknown;
        public DateTime LastUpdated = DateTime.MinValue;
        public string ErrorMessage = "";
        public bool IsFresh;

        public bool IsValid
        {
            get { return BatteryPercent.HasValue && BatteryPercent.Value >= 0 && BatteryPercent.Value <= 100; }
        }

        public BatteryReading Copy()
        {
            BatteryReading r = new BatteryReading();
            r.DeviceId = DeviceId;
            r.DeviceName = DeviceName;
            r.DeviceType = DeviceType;
            r.BatteryPercent = BatteryPercent;
            r.Status = Status;
            r.Connection = Connection;
            r.LastUpdated = LastUpdated;
            r.ErrorMessage = ErrorMessage;
            r.IsFresh = IsFresh;
            return r;
        }
    }

    public sealed class LowBatteryEventArgs : EventArgs
    {
        public BatteryReading Reading { get; private set; }

        public LowBatteryEventArgs(BatteryReading reading)
        {
            Reading = reading;
        }
    }

    public sealed class PlanInfo
    {
        public Guid Guid;
        public string Name = "";
        public bool IsActive;
    }

    public sealed class HidCollectionInfo
    {
        public string Path = "";
        public string InstanceId = "";
        public ushort VendorId;
        public ushort ProductId;
        public ushort Version;
        public ushort UsagePage;
        public ushort Usage;
        public ushort InputReportLength;
        public ushort OutputReportLength;
        public ushort FeatureReportLength;
        public string ProductName = "";
        public string InterfaceNumber = "";
        public bool HasBatteryStrength;
    }
}
