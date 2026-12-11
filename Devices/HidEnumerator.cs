using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using PowerHUB.Core;

namespace PowerHUB.Devices
{
    internal static class HidEnumerator
    {
        public static List<HidCollectionInfo> EnumeratePresent()
        {
            List<HidCollectionInfo> result = new List<HidCollectionInfo>();
            Guid g = NativeHid.GUID_DEVINTERFACE_HID;
            IntPtr set = NativeHid.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero,
                NativeHid.DIGCF_PRESENT | NativeHid.DIGCF_DEVICEINTERFACE);
            if (set == NativeHid.INVALID_HANDLE_VALUE) return result;

            try
            {
                NativeHid.SP_DEVICE_INTERFACE_DATA did = new NativeHid.SP_DEVICE_INTERFACE_DATA();
                did.cbSize = Marshal.SizeOf(typeof(NativeHid.SP_DEVICE_INTERFACE_DATA));
                NativeHid.SP_DEVINFO_DATA devInfo = new NativeHid.SP_DEVINFO_DATA();
                devInfo.cbSize = Marshal.SizeOf(typeof(NativeHid.SP_DEVINFO_DATA));

                for (uint index = 0; ; index++)
                {
                    if (!NativeHid.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, index, ref did))
                    {
                        if (Marshal.GetLastWin32Error() == NativeHid.ERROR_NO_MORE_ITEMS) break;
                        break;
                    }

                    int required;
                    NativeHid.SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out required, ref devInfo);
                    if (required <= 0) continue;
                    IntPtr detailBuffer = Marshal.AllocHGlobal(required);
                    try
                    {
                        Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                        if (!NativeHid.SetupDiGetDeviceInterfaceDetail(set, ref did, detailBuffer, required, out required, ref devInfo)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(detailBuffer.ToInt64() + 4));
                        HidCollectionInfo info = ReadCollection(path, set, ref devInfo);
                        if (info != null) result.Add(info);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuffer);
                    }
                }
            }
            finally
            {
                NativeHid.SetupDiDestroyDeviceInfoList(set);
            }
            return result;
        }

        private static HidCollectionInfo ReadCollection(string path, IntPtr set, ref NativeHid.SP_DEVINFO_DATA devInfo)
        {
            HidDevice device = HidDevice.Open(path, 0, false);
            if (device == null || device.IsInvalid)
            {
                if (device != null) device.Dispose();
                return null;
            }
            try
            {
                NativeHid.HIDD_ATTRIBUTES attrs = new NativeHid.HIDD_ATTRIBUTES();
                attrs.Size = Marshal.SizeOf(typeof(NativeHid.HIDD_ATTRIBUTES));
                if (!NativeHid.HidD_GetAttributes(device.Handle, ref attrs)) return null;

                IntPtr preparsed;
                if (!NativeHid.HidD_GetPreparsedData(device.Handle, out preparsed)) return null;
                NativeHid.HIDP_CAPS caps;
                HidBatteryCap batteryCap;
                try
                {
                    caps = new NativeHid.HIDP_CAPS();
                    caps.Reserved = new ushort[17];
                    if (NativeHid.HidP_GetCaps(preparsed, ref caps) != NativeHid.HIDP_STATUS_SUCCESS) return null;
                    batteryCap = null;
                    HidCapsReader.TryFindBatteryStrength(preparsed, out batteryCap);
                }
                finally
                {
                    NativeHid.HidD_FreePreparsedData(preparsed);
                }

                StringBuilder product = new StringBuilder(256);
                NativeHid.HidD_GetProductString(device.Handle, product, product.Capacity);
                StringBuilder instance = new StringBuilder(1024);
                NativeHid.SetupDiGetDeviceInstanceId(set, ref devInfo, instance, instance.Capacity);

                HidCollectionInfo info = new HidCollectionInfo();
                info.Path = path;
                info.InstanceId = instance.ToString();
                info.VendorId = attrs.VendorID;
                info.ProductId = attrs.ProductID;
                info.Version = attrs.VersionNumber;
                info.UsagePage = caps.UsagePage;
                info.Usage = caps.Usage;
                info.InputReportLength = caps.InputReportByteLength;
                info.OutputReportLength = caps.OutputReportByteLength;
                info.FeatureReportLength = caps.FeatureReportByteLength;
                info.ProductName = CleanProductName(product.ToString());
                info.InterfaceNumber = ReadInterfaceNumber(path);
                info.HasBatteryStrength = batteryCap != null;
                return info;
            }
            finally
            {
                device.Dispose();
            }
        }

        private static string CleanProductName(string name)
        {
            if (name == null) return "";
            string value = name.Trim();
            string[] suffixes = { " dongle", " Dongle", "接收器", " 接收器" };
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (string suffix in suffixes)
                {
                    if (value.Length > suffix.Length && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        value = value.Substring(0, value.Length - suffix.Length).TrimEnd();
                        changed = true;
                    }
                }
            }
            return value;
        }

        private static string ReadInterfaceNumber(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string lower = path.ToLowerInvariant();
            int marker = lower.IndexOf("&mi_", StringComparison.Ordinal);
            if (marker < 0) return "";
            int start = marker + 4;
            int end = start;
            while (end < lower.Length && char.IsDigit(lower[end])) end++;
            return end > start ? lower.Substring(start, end - start) : "";
        }
    }
}
