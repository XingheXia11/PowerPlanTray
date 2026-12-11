using System;
using System.Collections.Generic;
using System.Threading;
using PowerHUB.Core;
using PowerHUB.Devices;
using PowerHUB.Utils;

namespace PowerHUB.Core
{
    public sealed class DeviceManager : IDisposable
    {
        private readonly object sync = new object();
        private readonly List<IBatteryProvider> providers = new List<IBatteryProvider>();
        private readonly Dictionary<string, BatteryReading> lastKnown = new Dictionary<string, BatteryReading>();
        private readonly Dictionary<string, bool> lowNotified = new Dictionary<string, bool>();
        private readonly int intervalMs;
        private readonly bool keepLastReading;
        private readonly bool showDisconnected;
        private bool lowBatteryAlert;
        private int lowBatteryThreshold = 20;
        private readonly ManualResetEvent wake = new ManualResetEvent(false);
        private Thread worker;
        private volatile bool stopping;
        private List<BatteryReading> snapshot = new List<BatteryReading>();

        public DeviceManager(int refreshSeconds, bool keepLastReading, bool showDisconnected, bool standardHidBattery)
        {
            intervalMs = Math.Max(5, refreshSeconds) * 1000;
            this.keepLastReading = keepLastReading;
            this.showDisconnected = showDisconnected;
            providers.Add(new MchoseBatteryProvider());
            providers.Add(new AtkBatteryProvider());
            if (standardHidBattery) providers.Add(new StandardHidBatteryProvider());
        }

        public event EventHandler Updated;
        public event EventHandler<LowBatteryEventArgs> LowBatteryDetected;

        public bool LowBatteryAlert
        {
            get { return lowBatteryAlert; }
            set { lowBatteryAlert = value; }
        }

        public int LowBatteryThreshold
        {
            get { return lowBatteryThreshold; }
            set { lowBatteryThreshold = Math.Max(5, Math.Min(50, value)); }
        }

        public List<BatteryReading> Snapshot()
        {
            lock (sync)
            {
                List<BatteryReading> copy = new List<BatteryReading>(snapshot.Count);
                foreach (BatteryReading reading in snapshot) copy.Add(reading.Copy());
                return copy;
            }
        }

        public void Start()
        {
            if (worker != null) return;
            stopping = false;
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Name = "PowerHUB.DeviceManager";
            worker.Start();
            Logger.Info("设备监控已启动，轮询间隔 " + intervalMs + " ms");
        }

        public void RequestRefresh()
        {
            wake.Set();
        }

        public void Stop()
        {
            stopping = true;
            wake.Set();
            Thread thread = worker;
            if (thread != null)
            {
                try { thread.Join(5000); } catch { }
            }
            worker = null;
            Logger.Info("设备监控已停止");
        }

        public void Dispose()
        {
            Stop();
        }

        private void Loop()
        {
            while (!stopping)
            {
                try
                {
                    PollOnce();
                }
                catch (Exception ex)
                {
                    Logger.Error("设备轮询异常：" + ex.GetType().Name + " " + ex.Message);
                }
                if (stopping) break;
                RaiseUpdated();
                wake.WaitOne(intervalMs);
                wake.Reset();
            }
        }

        private void PollOnce()
        {
            List<HidCollectionInfo> collections = HidEnumerator.EnumeratePresent();
            Dictionary<string, BatteryReading> fresh = new Dictionary<string, BatteryReading>();
            Dictionary<string, BatteryReading> statusUpdates = new Dictionary<string, BatteryReading>();
            HashSet<string> seen = new HashSet<string>();
            List<BatteryReading> alerts = new List<BatteryReading>();

            foreach (HidCollectionInfo collection in collections)
            {
                IBatteryProvider provider = FindProvider(collection);
                if (provider == null) continue;
                BatteryReading reading;
                try
                {
                    reading = provider.Query(collection);
                }
                catch (Exception ex)
                {
                    Logger.Error(provider.Name + " 查询异常：" + ex.GetType().Name + " " + ex.Message);
                    continue;
                }
                seen.Add(reading.DeviceId);
                statusUpdates[reading.DeviceId] = reading;
                Logger.Debug(provider.Name + " 查询 " + collection.ProductName + " -> " + reading.Status +
                    (reading.BatteryPercent.HasValue ? " " + reading.BatteryPercent.Value + "%" : ""));
                if (reading.IsFresh && reading.IsValid)
                {
                    reading.LastUpdated = DateTime.Now;
                    fresh[reading.DeviceId] = reading;
                }
            }

            lock (sync)
            {
                foreach (KeyValuePair<string, BatteryReading> pair in fresh)
                {
                    lastKnown[pair.Key] = pair.Value;
                }

                if (lowBatteryAlert)
                {
                    foreach (KeyValuePair<string, BatteryReading> pair in fresh)
                    {
                        BatteryReading reading = pair.Value;
                        bool low = reading.Status == DeviceStatus.Active && reading.BatteryPercent.HasValue &&
                                   reading.BatteryPercent.Value <= lowBatteryThreshold;
                        bool notified = lowNotified.ContainsKey(pair.Key);
                        if (low && !notified)
                        {
                            lowNotified[pair.Key] = true;
                            alerts.Add(reading.Copy());
                        }
                        else if (!low && notified)
                        {
                            lowNotified.Remove(pair.Key); // 充电或回升后复位，下次再低电量会重新提醒
                        }
                    }
                    List<string> stale = new List<string>();
                    foreach (string id in lowNotified.Keys)
                    {
                        if (!seen.Contains(id)) stale.Add(id);
                    }
                    foreach (string id in stale) lowNotified.Remove(id);
                }

                List<string> remove = new List<string>();
                List<BatteryReading> current = new List<BatteryReading>();
                foreach (KeyValuePair<string, BatteryReading> pair in lastKnown)
                {
                    string id = pair.Key;
                    BatteryReading reading = pair.Value.Copy();
                    if (!seen.Contains(id))
                    {
                        if (!showDisconnected) { remove.Add(id); continue; }
                        reading.Status = DeviceStatus.DongleMissing;
                        reading.IsFresh = false;
                    }
                    else if (!fresh.ContainsKey(id))
                    {
                        reading.IsFresh = false;
                        BatteryReading update;
                        if (statusUpdates.TryGetValue(id, out update))
                        {
                            reading.Status = update.Status;
                            reading.ErrorMessage = update.ErrorMessage;
                            if (update.Connection != ConnectionType.Unknown) reading.Connection = update.Connection;
                        }
                    }
                    if (!keepLastReading) reading.BatteryPercent = null;
                    current.Add(reading);
                }
                foreach (string id in remove) lastKnown.Remove(id);

                ApplyDuplicateNames(current);
                current.Sort(delegate(BatteryReading a, BatteryReading b)
                {
                    return Rank(a.DeviceType).CompareTo(Rank(b.DeviceType));
                });
                snapshot = current;
            }

            foreach (BatteryReading alert in alerts)
            {
                EventHandler<LowBatteryEventArgs> handler = LowBatteryDetected;
                if (handler == null) break;
                try { handler(this, new LowBatteryEventArgs(alert)); }
                catch (Exception ex) { Logger.Error("低电量提醒异常：" + ex.Message); }
            }
        }

        private IBatteryProvider FindProvider(HidCollectionInfo collection)
        {
            foreach (IBatteryProvider provider in providers)
            {
                if (provider.CanHandle(collection)) return provider;
            }
            return null;
        }

        private static int Rank(DeviceKind kind)
        {
            if (kind == DeviceKind.Mouse) return 0;
            if (kind == DeviceKind.Headset) return 1;
            if (kind == DeviceKind.Keyboard) return 2;
            if (kind == DeviceKind.Controller) return 3;
            return 4;
        }

        private static void ApplyDuplicateNames(List<BatteryReading> readings)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (BatteryReading reading in readings)
            {
                int count;
                counts.TryGetValue(reading.DeviceName, out count);
                count++;
                counts[reading.DeviceName] = count;
                if (count > 1) reading.DeviceName = reading.DeviceName + " #" + count;
            }
        }

        private void RaiseUpdated()
        {
            EventHandler handler = Updated;
            if (handler == null) return;
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex) { Logger.Error("设备更新事件异常：" + ex.Message); }
        }
    }
}
