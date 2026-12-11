using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PowerHUB.Devices
{
    internal sealed class HidDevice : IDisposable
    {
        private SafeFileHandle handle;
        private readonly string path;

        private HidDevice(string path, SafeFileHandle handle)
        {
            this.path = path;
            this.handle = handle;
        }

        public string Path { get { return path; } }
        public bool IsInvalid { get { return handle == null || handle.IsInvalid; } }
        public IntPtr Handle { get { return handle == null ? NativeHid.INVALID_HANDLE_VALUE : handle.DangerousGetHandle(); } }

        public static HidDevice Open(string path, uint access, bool overlapped)
        {
            IntPtr h = NativeHid.CreateFile(path, access,
                NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
                IntPtr.Zero, NativeHid.OPEN_EXISTING,
                overlapped ? NativeHid.FILE_FLAG_OVERLAPPED : 0, IntPtr.Zero);
            if (h == NativeHid.INVALID_HANDLE_VALUE) return null;
            return new HidDevice(path, new SafeFileHandle(h, true));
        }

        public bool SetFeature(byte[] report)
        {
            if (IsInvalid || report == null || report.Length == 0) return false;
            return NativeHid.HidD_SetFeature(Handle, report, report.Length);
        }

        public byte[] GetFeature(byte reportId, int length)
        {
            if (IsInvalid || length <= 0) return null;
            byte[] buffer = new byte[length];
            buffer[0] = reportId;
            if (!NativeHid.HidD_GetFeature(Handle, buffer, buffer.Length)) return null;
            return buffer;
        }

        public byte[] GetInputReport(byte reportId, int length)
        {
            if (IsInvalid || length <= 0) return null;
            byte[] buffer = new byte[length];
            buffer[0] = reportId;
            if (!NativeHid.HidD_GetInputReport(Handle, buffer, buffer.Length)) return null;
            return buffer;
        }

        public bool Flush()
        {
            return !IsInvalid && NativeHid.HidD_FlushQueue(Handle);
        }

        public bool WriteReport(byte[] report, int timeoutMs)
        {
            if (IsInvalid || report == null || report.Length == 0) return false;
            GCHandle pin = GCHandle.Alloc(report, GCHandleType.Pinned);
            using (EventWaitHandle evt = new EventWaitHandle(false, EventResetMode.ManualReset))
            {
                NativeHid.OVERLAPPED ov = new NativeHid.OVERLAPPED();
                ov.hEvent = evt.SafeWaitHandle.DangerousGetHandle();
                try
                {
                    int written;
                    bool completed = NativeHid.WriteFile(Handle, report, report.Length, out written, ref ov);
                    if (!completed)
                    {
                        if (Marshal.GetLastWin32Error() != NativeHid.ERROR_IO_PENDING) return false;
                        uint wait = NativeHid.WaitForSingleObject(ov.hEvent, (uint)Math.Max(1, timeoutMs));
                        if (wait == NativeHid.WAIT_TIMEOUT)
                        {
                            CompleteCancelledIo(Handle, ref ov, evt);
                            return false;
                        }
                        if (wait != NativeHid.WAIT_OBJECT_0) return false;
                        completed = NativeHid.GetOverlappedResult(Handle, ref ov, out written, false);
                    }
                    return completed && written == report.Length;
                }
                finally
                {
                    pin.Free();
                }
            }
        }

        // 返回字节数；0 超时，-1 错误。
        public int ReadReport(byte[] buffer, int timeoutMs)
        {
            if (IsInvalid || buffer == null || buffer.Length == 0) return -1;
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            using (EventWaitHandle evt = new EventWaitHandle(false, EventResetMode.ManualReset))
            {
                NativeHid.OVERLAPPED ov = new NativeHid.OVERLAPPED();
                ov.hEvent = evt.SafeWaitHandle.DangerousGetHandle();
                try
                {
                    int read;
                    bool completed = NativeHid.ReadFile(Handle, buffer, buffer.Length, out read, ref ov);
                    if (!completed)
                    {
                        if (Marshal.GetLastWin32Error() != NativeHid.ERROR_IO_PENDING) return -1;
                        uint wait = NativeHid.WaitForSingleObject(ov.hEvent, (uint)Math.Max(1, timeoutMs));
                        if (wait == NativeHid.WAIT_TIMEOUT)
                        {
                            CompleteCancelledIo(Handle, ref ov, evt);
                            return 0;
                        }
                        if (wait != NativeHid.WAIT_OBJECT_0) return -1;
                        completed = NativeHid.GetOverlappedResult(Handle, ref ov, out read, false);
                    }
                    return completed && read > 0 ? read : -1;
                }
                finally
                {
                    pin.Free();
                }
            }
        }

        private static void CompleteCancelledIo(IntPtr handle, ref NativeHid.OVERLAPPED ov, EventWaitHandle evt)
        {
            NativeHid.CancelIoEx(handle, IntPtr.Zero);
            NativeHid.WaitForSingleObject(ov.hEvent, NativeHid.INFINITE);
            int transferred;
            NativeHid.GetOverlappedResult(handle, ref ov, out transferred, false);
        }

        public void Dispose()
        {
            SafeFileHandle h = handle;
            handle = null;
            if (h != null && !h.IsInvalid) h.Dispose();
        }
    }
}
