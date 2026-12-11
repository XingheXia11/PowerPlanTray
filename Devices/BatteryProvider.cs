using PowerHUB.Core;

namespace PowerHUB.Devices
{
    internal interface IBatteryProvider
    {
        string Name { get; }
        bool CanHandle(HidCollectionInfo collection);
        BatteryReading Query(HidCollectionInfo collection);
    }
}
