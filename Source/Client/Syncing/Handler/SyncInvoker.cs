using System.Reflection;
using HarmonyLib;

namespace Multiplayer.Client;

internal static class SyncInvoker
{
    internal static FastInvokeHandler Create(MethodInfo method)
    {
        // Harmony 3 rc.2 routes the short integer for argument index 9 through Cecil's byte overload.
        if (method.GetParameters().Length <= 9) return HarmonyLib.MethodInvoker.GetHandler(method);
        return (target, args) => method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, args, null);
    }
}
