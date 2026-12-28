using System;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Qige
{
    // .NET Framework's AutomationElement predates IUIAutomationElement3.
    // Resolve the exact runtime ID below the original tray HWND every time.
    // Never send mouse input or invoke the overflow chevron.
    internal static class TrayContextMenu
    {
        private static readonly Guid Client=new Guid("FF48DBA4-60EF-4201-AA87-54103EEF594E");
        private static readonly Guid Automation=new Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");
        private static readonly Guid Element3=new Guid("8471DF34-AEE0-4A01-A7DE-7DB9AF12C296");

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(ref Guid cls,IntPtr outer,uint context,ref Guid iid,out IntPtr instance);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FromHandle(IntPtr self,IntPtr hwnd,out IntPtr element);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PropertyCondition(IntPtr self,int property,[MarshalAs(UnmanagedType.Struct)]object value,out IntPtr condition);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FindFirst(IntPtr self,int scope,IntPtr condition,out IntPtr element);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ShowMenu(IntPtr self);

        // Slots from the fixed interfaces in UIAutomationClient.h, including IUnknown.
        private static T Method<T>(IntPtr instance,int slot) where T:class
        {
            var fn=Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),IntPtr.Size*slot);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn,typeof(T));
        }

        internal static bool TryShow(IntPtr bar,int[] runtimeId,bool probeOnly=false)
        {
            if(bar==IntPtr.Zero || runtimeId==null || runtimeId.Length==0) return false;
            IntPtr client=IntPtr.Zero,root=IntPtr.Zero,condition=IntPtr.Zero,item=IntPtr.Zero,menu=IntPtr.Zero;
            var cls=Client;
            var iid=Automation;
            var element=Element3;
            try
            {
                if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref iid,out client)<0) return false;
                if(Method<FromHandle>(client,6)(client,bar,out root)<0 || root==IntPtr.Zero) return false;
                if(Method<PropertyCondition>(client,23)(client,AutomationElement.RuntimeIdProperty.Id,runtimeId,out condition)<0 ||
                    condition==IntPtr.Zero) return false;
                if(Method<FindFirst>(root,5)(root,(int)TreeScope.Descendants,condition,out item)<0 || item==IntPtr.Zero) return false;
                if(Marshal.QueryInterface(item,ref element,out menu)<0) return false;
                return probeOnly || Method<ShowMenu>(menu,91)(menu)==0;
            }
            finally
            {
                if(menu!=IntPtr.Zero) Marshal.Release(menu);
                if(item!=IntPtr.Zero) Marshal.Release(item);
                if(condition!=IntPtr.Zero) Marshal.Release(condition);
                if(root!=IntPtr.Zero) Marshal.Release(root);
                if(client!=IntPtr.Zero) Marshal.Release(client);
            }
        }
    }
}
