using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static class IslandAudioOutput
    {
        internal struct Level { public bool Active; public float Peak; }
        internal struct Volume { public int Percent; public bool Muted; }

        // Reopen the current output for each operation: headphones can change while the panel is open.
        internal static Volume MasterVolume(int? percent,bool? muted)
        {
            IDeviceEnumerator enumerator=null;
            IDevice output=null;
            object controller=null;
            try
            {
                enumerator=(IDeviceEnumerator)new DeviceEnumerator();
                const int Render=0,Multimedia=1,AllContexts=23;
                enumerator.GetDefaultAudioEndpoint(Render,Multimedia,out output);
                var id=typeof(IEndpointVolume).GUID;
                output.Activate(ref id,AllContexts,IntPtr.Zero,out controller);
                var volume=(IEndpointVolume)controller;
                if(percent.HasValue) volume.SetMasterVolumeLevelScalar(Math.Max(0,Math.Min(100,percent.Value))/100f,IntPtr.Zero);
                if(muted.HasValue) volume.SetMute(muted.Value,IntPtr.Zero);
                float value; bool silent;
                volume.GetMasterVolumeLevelScalar(out value);
                volume.GetMute(out silent);
                return new Volume { Percent=(int)Math.Round(value*100),Muted=silent };
            }
            finally { Release(controller);Release(output);Release(enumerator); }
        }

        internal static Level Read(int[] processIds)
        {
            IDeviceEnumerator enumerator=null;
            IDeviceCollection devices=null;
            var level=new Level();
            try
            {
                enumerator=(IDeviceEnumerator)new DeviceEnumerator();
                const int Render=0, DeviceActive=1;
                enumerator.EnumAudioEndpoints(Render,DeviceActive,out devices);
                uint count;
                devices.GetCount(out count);
                for (uint i=0; i<count; i++)
                {
                    IDevice device=null;
                    try
                    {
                        devices.Item(i,out device);
                        var sample=ReadDevice(device,processIds);
                        level.Active|=sample.Active;
                        level.Peak=Math.Max(level.Peak,sample.Peak);
                    }
                    catch (COMException) { } // An output can be unplugged during enumeration.
                    catch (InvalidCastException) { }
                    finally { Release(device); }
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally { Release(devices); Release(enumerator); }
            return level;
        }

        private static Level ReadDevice(IDevice device,int[] processIds)
        {
            object manager=null;
            ISessionEnumerator sessions=null;
            var level=new Level();
            try
            {
                const int AllContexts=23, SessionActive=1;
                var id=typeof(ISessionManager).GUID;
                device.Activate(ref id,AllContexts,IntPtr.Zero,out manager);
                ((ISessionManager)manager).GetSessionEnumerator(out sessions);
                int count;
                sessions.GetCount(out count);
                for (int i=0; i<count; i++)
                {
                    ISessionControl session=null;
                    try
                    {
                        sessions.GetSession(i,out session);
                        uint pid;
                        session.GetProcessId(out pid);
                        if (!processIds.Contains((int)pid)) continue;
                        int state;
                        session.GetState(out state);
                        if (state!=SessionActive) continue;
                        level.Active=true;
                        var meter=session as IAudioMeter;
                        if (meter==null) continue;
                        float peak;
                        meter.GetPeakValue(out peak);
                        level.Peak=Math.Max(level.Peak,peak);
                    }
                    catch (COMException) { } // Sessions can end at any time.
                    catch (InvalidCastException) { }
                    finally { Release(session); }
                }
                return level;
            }
            finally { Release(sessions); Release(manager); }
        }

        private static void Release(object instance)
        {
            if (instance!=null) Marshal.ReleaseComObject(instance);
        }

        // The interface declarations retain the native inheritance order for the slots used here.
        [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class DeviceEnumerator { }

        [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow,int stateMask,out IDeviceCollection devices);
            void GetDefaultAudioEndpoint(int flow,int role,out IDevice output);
        }

        [ComImport,Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEndpointVolume
        {
            void RegisterControlChangeNotify(IntPtr callback);
            void UnregisterControlChangeNotify(IntPtr callback);
            void GetChannelCount(out uint count);
            void SetMasterVolumeLevel(float level,IntPtr context);
            void SetMasterVolumeLevelScalar(float level,IntPtr context);
            void GetMasterVolumeLevel(out float level);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(uint channel,float level,IntPtr context);
            void SetChannelVolumeLevelScalar(uint channel,float level,IntPtr context);
            void GetChannelVolumeLevel(uint channel,out float level);
            void GetChannelVolumeLevelScalar(uint channel,out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)]bool muted,IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)]out bool muted);
        }

        [ComImport,Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            void GetCount(out uint count);
            void Item(uint index,out IDevice device);
        }

        [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            void Activate(ref Guid id,int context,IntPtr arguments,[MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport,Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionManager
        {
            void GetAudioSessionControl(IntPtr session,uint flags,out IntPtr control);
            void GetSimpleAudioVolume(IntPtr session,uint flags,out IntPtr volume);
            void GetSessionEnumerator(out ISessionEnumerator sessions);
        }

        [ComImport,Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionEnumerator
        {
            void GetCount(out int count);
            void GetSession(int index,out ISessionControl control);
        }

        [ComImport,Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionControl
        {
            void GetState(out int state);
            void GetDisplayName(out IntPtr value);
            void SetDisplayName(IntPtr value,ref Guid context);
            void GetIconPath(out IntPtr value);
            void SetIconPath(IntPtr value,ref Guid context);
            void GetGroupingParam(out Guid grouping);
            void SetGroupingParam(ref Guid grouping,ref Guid context);
            void RegisterAudioSessionNotification(IntPtr callback);
            void UnregisterAudioSessionNotification(IntPtr callback);
            void GetSessionIdentifier(out IntPtr value);
            void GetSessionInstanceIdentifier(out IntPtr value);
            void GetProcessId(out uint id);
        }

        [ComImport,Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeter
        {
            void GetPeakValue(out float value);
        }
    }
}
