using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class AndroidPhoneUsbWatcher : IDisposable
    {
        // The device-interface class published by the Android Windows ADB driver.
        private static readonly Guid AdbInterface = new Guid("F72FE0D4-CBCB-407D-8814-9ED673D0DD6B");
        private readonly AndroidPhoneTools tools;
        private readonly Func<bool> manualUsbActive;
        private readonly Func<AndroidPhoneWindow> phone;
        private readonly Action<string> report;
        private readonly HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private WindowEvents source;
        private IntPtr registration;
        private DispatcherTimer retry;
        private CancellationTokenSource active;
        private string activePath;
        private bool disposed;

        internal AndroidPhoneUsbWatcher(AndroidPhoneTools tools, Func<bool> manualUsbActive, Func<AndroidPhoneWindow> phone, Action<string> report)
        {
            this.tools = tools;
            this.manualUsbActive = manualUsbActive;
            this.phone = phone;
            this.report = report;
        }

        internal void Start(WindowEvents target)
        {
            source = target;
            source.AddHook(DeviceChanged);
            var filter = new DeviceInterface { Size = Marshal.SizeOf(typeof(DeviceInterface)), Type = 5, ClassGuid = AdbInterface };
            registration=WindowEvents.Device!=null ? WindowEvents.Device(target.Handle,IntPtr.Zero,ref filter.ClassGuid) :
                RegisterDeviceNotificationW(target.Handle,ref filter,0);
            retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            retry.Tick += (s,e) => RefreshPresent();
            source.Dispatcher.BeginInvoke(new Action(RefreshPresent));
        }

        private void RefreshPresent()
        {
            if (disposed) return;
            Guid id = AdbInterface;
            int length;
            if (CM_Get_Device_Interface_List_SizeW(out length, ref id, null, 0) == 0 && length > 0)
            {
                char[] list = new char[length];
                if (CM_Get_Device_Interface_ListW(ref id, null, list, length, 0) == 0)
                {
                    present.Clear();
                    present.UnionWith(new string(list).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries));
                    handled.IntersectWith(present);
                    Reconcile();
                    if (registration != IntPtr.Zero) { retry.Stop(); return; }
                }
            }
            retry.Start();
        }

        private IntPtr DeviceChanged(IntPtr hwnd, int message, IntPtr kind, IntPtr info, ref bool consumed)
        {
            const int arrival = 0x8000, removal = 0x8004;
            if (message == 0x219 && (kind.ToInt64() == arrival || kind.ToInt64() == removal) && info != IntPtr.Zero &&
                Marshal.ReadInt32(info, 4) == 5)
            {
                var device = (DeviceInterface)Marshal.PtrToStructure(info, typeof(DeviceInterface));
                if (device.ClassGuid == AdbInterface)
                {
                    int offset = Marshal.OffsetOf(typeof(DeviceInterface), "Name").ToInt32();
                    string path = Marshal.PtrToStringUni(IntPtr.Add(info, offset), Math.Max(0, (device.Size - offset) / 2)).TrimEnd('\0');
                    bool attached = kind.ToInt64() == arrival;
                    source.Dispatcher.BeginInvoke(new Action(() => SetPresent(path, attached)));
                }
            }
            return IntPtr.Zero;
        }

        internal void SetPresent(string path, bool attached)
        {
            if (disposed || String.IsNullOrEmpty(path)) return;
            if (attached) present.Add(path);
            else { present.Remove(path); handled.Remove(path); }
            Reconcile();
        }

        internal void ClaimManualUsb()
        {
            handled.UnionWith(present);
            if (active != null) active.Cancel();
        }

        private async void Reconcile()
        {
            if (disposed) return;
            if (active != null)
            {
                if (!present.Contains(activePath)) active.Cancel();
                return;
            }
            if (present.Count != 1) return;
            string path = present.First();
            if (!handled.Add(path)) return;
            using (var cable = new CancellationTokenSource())
            {
                active = cable;
                activePath = path;
                try
                {
                    if (!manualUsbActive())
                    {
                        await tools.Prepare(cable.Token);
                        await new AndroidPhoneSession(tools.DirectoryPath).WaitForAuthorizedUsb(cable.Token);
                        cable.Token.ThrowIfCancellationRequested();
                        if (present.Count == 1) await phone().MirrorInsertedUsb(cable.Token, report);
                        else handled.Remove(path);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!disposed && !cable.IsCancellationRequested)
                    {
                        if (present.Count > 1) handled.Remove(path);
                        else report(ex.Message);
                    }
                }
                finally { active = null; activePath = null; }
            }
            // An unplug/replug can arrive while the previous scrcpy is still closing.
            Reconcile();
        }

        public void Dispose()
        {
            disposed = true;
            if (retry != null) retry.Stop();
            if (registration != IntPtr.Zero)
            {
                var id=AdbInterface;
                if(WindowEvents.Device!=null) WindowEvents.Device(IntPtr.Zero,registration,ref id);
                else UnregisterDeviceNotification(registration);
                registration=IntPtr.Zero;
            }
            if (source != null && !source.IsDisposed) source.RemoveHook(DeviceChanged);
            if (active != null) active.Cancel();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DeviceInterface
        {
            public int Size, Type, Reserved;
            public Guid ClassGuid;
            public ushort Name;
        }
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr RegisterDeviceNotificationW(IntPtr target, ref DeviceInterface filter, int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterDeviceNotification(IntPtr notification);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out int size, ref Guid id, string device, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid id, string device, [Out] char[] list, int size, int flags);
    }
}
