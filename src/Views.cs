using System;
using System.Windows;

namespace Qige
{
    internal static class Views
    {
        // Component-qualified paths work in both Qige.exe and the isolated test host.
        private static readonly string prefix="/"+typeof(Views).Assembly.GetName().Name+";component/";
        internal static T Load<T>(string page) where T:class
        {
            return (T)Application.LoadComponent(new Uri(prefix+page,UriKind.Relative));
        }
    }
}
