using System;
using System.Collections.Generic;
using System.IO;
using PowerHUB.Core;
using PowerHUB.Devices;
using PowerHUB.Utils;

internal static class DeviceSmokeTest
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Logger.DebugEnabled = true;

        // 配置读写回环：验证设置页保存后能被重新加载（写完立刻还原现场）
        if (Array.IndexOf(args, "--config") >= 0)
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PowerHUB.ini");
            string backup = File.Exists(path) ? File.ReadAllText(path) : null;
            try
            {
                AppConfig cfg = AppConfig.Load();
                cfg.LowBatteryAlert = false;
                cfg.LowBatteryThreshold = 35;
                cfg.StandardHidBattery = true;
                cfg.RefreshInterval = 25;
                cfg.Save();

                AppConfig reloaded = AppConfig.Load();
                bool ok = reloaded.LowBatteryAlert == false && reloaded.LowBatteryThreshold == 35 &&
                          reloaded.StandardHidBattery == true && reloaded.RefreshInterval == 25;
                Console.WriteLine("config round-trip: " + (ok ? "OK" : "FAILED"));
                Console.WriteLine("  alert={0} threshold={1} standard={2} interval={3}",
                    reloaded.LowBatteryAlert, reloaded.LowBatteryThreshold, reloaded.StandardHidBattery, reloaded.RefreshInterval);

                // 坏配置不能崩：数字乱码必须回退默认值，布尔乱码沿用“非假即真”的既有语义
                File.WriteAllText(path, "[DeviceBattery]\r\nLowBatteryThreshold=abc\r\nStandardHidBattery=xyz\r\nLowBatteryAlert=\r\n");
                AppConfig broken = AppConfig.Load();
                bool safe = broken.LowBatteryThreshold == 20 && broken.LowBatteryAlert == true;
                Console.WriteLine("bad config fallback: " + (safe ? "OK" : "FAILED") +
                    " threshold=" + broken.LowBatteryThreshold + " alert=" + broken.LowBatteryAlert +
                    " standard=" + broken.StandardHidBattery);
                return ok && safe ? 0 : 5;
            }
            finally
            {
                if (backup != null) File.WriteAllText(path, backup);
                else if (File.Exists(path)) File.Delete(path);
            }
        }
        if (Array.IndexOf(args, "--manager") >= 0)
        {
            DeviceManager manager = new DeviceManager(5, true, true, Array.IndexOf(args, "--standard") >= 0);
            manager.Updated += delegate(object sender, EventArgs e)
            {
                List<BatteryReading> snapshot = manager.Snapshot();
                Console.WriteLine("[manager] devices=" + snapshot.Count);
                foreach (BatteryReading reading in snapshot)
                    Console.WriteLine("  {0} | {1} | {2} | {3}", reading.DeviceId, reading.DeviceName,
                        reading.Status, reading.BatteryPercent.HasValue ? reading.BatteryPercent.Value + "%" : "no-value");
            };
            bool checkLowBattery = Array.IndexOf(args, "--low-battery") >= 0;
            int alerts = 0;
            if (checkLowBattery)
            {
                manager.LowBatteryAlert = true;
                manager.LowBatteryThreshold = 50;
                manager.LowBatteryDetected += delegate(object sender, LowBatteryEventArgs e)
                {
                    alerts++;
                    Console.WriteLine("[alert] {0} {1}%", e.Reading.DeviceName, e.Reading.BatteryPercent);
                };
            }
            manager.Start();
            System.Threading.Thread.Sleep(checkLowBattery ? 13000 : 3500); // 低电量去重要跨两轮以上轮询
            manager.Stop();
            if (checkLowBattery)
            {
                Console.WriteLine("alerts=" + alerts);
                return alerts == 1 ? 0 : 4;
            }
            return 0;
        }
        List<HidCollectionInfo> collections = HidEnumerator.EnumeratePresent();
        Console.WriteLine("HID collections: " + collections.Count);
        bool withStandard = Array.IndexOf(args, "--standard") >= 0;
        foreach (HidCollectionInfo collection in collections)
        {
            if (collection.HasBatteryStrength)
                Console.WriteLine("[standard] {0:X4}:{1:X4} \"{2}\" 声明 Battery Strength",
                    collection.VendorId, collection.ProductId, collection.ProductName);
        }
        int matched = 0;
        int valid = 0;
        List<IBatteryProvider> providers = new List<IBatteryProvider>();
        providers.Add(new MchoseBatteryProvider());
        providers.Add(new AtkBatteryProvider());
        if (withStandard) providers.Add(new StandardHidBatteryProvider());
        foreach (HidCollectionInfo collection in collections)
        {
            foreach (IBatteryProvider provider in providers)
            {
                if (!provider.CanHandle(collection)) continue;
                matched++;
                BatteryReading reading = provider.Query(collection);
                Console.WriteLine("{0} | {1} | {2} | {3} | {4}", provider.Name,
                    reading.DeviceName, reading.Status,
                    reading.BatteryPercent.HasValue ? reading.BatteryPercent.Value + "%" : "no-value",
                    reading.ErrorMessage);
                if (reading.IsFresh && reading.IsValid) valid++;
            }
        }
        Console.WriteLine("matched={0}, valid={1}", matched, valid);
        bool requireMchose = Array.IndexOf(args, "--require-mchose") >= 0;
        bool requireAtk = Array.IndexOf(args, "--require-atk") >= 0;
        if (requireMchose && !HasProviderResult(collections, providers, "MCHOSE")) return 2;
        if (requireAtk && !HasProviderResult(collections, providers, "ATK")) return 3;
        return matched > 0 && valid > 0 ? 0 : 1;
    }

    private static bool HasProviderResult(List<HidCollectionInfo> collections, List<IBatteryProvider> providers, string providerName)
    {
        foreach (HidCollectionInfo collection in collections)
        {
            foreach (IBatteryProvider provider in providers)
            {
                if (provider.Name != providerName || !provider.CanHandle(collection)) continue;
                BatteryReading reading = provider.Query(collection);
                if (reading.IsFresh && reading.IsValid) return true;
            }
        }
        return false;
    }
}
