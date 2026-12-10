using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Qige
{
    internal static class WinRtOperation
    {
        private static readonly MethodInfo AsTask = typeof(System.WindowsRuntimeSystemExtensions).GetMethods()
            .Single(m => m.Name=="AsTask" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length==1 &&
                m.GetParameters().Length==1 && m.GetParameters()[0].ParameterType.GetGenericTypeDefinition().FullName=="Windows.Foundation.IAsyncOperation`1");

        internal static async Task<object> Call(object instance,MethodInfo method,params object[] arguments)
        {
            var operation=method.Invoke(instance,arguments);
            var task=(Task)AsTask.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null,new[]{operation});
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result").GetValue(task);
        }
    }
}
