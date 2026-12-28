using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PawnSettings
{
    internal static Func<ModSettings> Register(string key, Type settings, string mod)
    {
        var type = settings.Assembly.GetType(mod, true);
        var getter = typeof(Mod).GetMethod(nameof(Mod.GetSettings)).MakeGenericMethod(settings);
        return HostSettings.Register(key,
            () => (ModSettings)getter.Invoke(LoadedModManager.runningModClasses[type], null),
            () => (ModSettings)Activator.CreateInstance(settings));
    }

    internal static void Redirect(List<CodeInstruction> il, Type settings, Type hooks, string name)
    {
        var read = AccessTools.Method(hooks, name);
        int count = 0;
        for (int i = il.Count - 1; i >= 0; i--)
        {
            if (!(il[i].opcode == OpCodes.Ldsfld && il[i].operand is FieldInfo f && f.FieldType == settings ||
                il[i].opcode == OpCodes.Callvirt && il[i].operand is MethodInfo m && m.Name == "GetSettings" && m.ReturnType == settings)) continue;
            il.Insert(i + 1, new CodeInstruction(OpCodes.Call, read));
            il.Insert(i + 2, new CodeInstruction(OpCodes.Castclass, settings));
            count++;
        }
        if (count != 1) throw new InvalidOperationException($"Unexpected reads of {settings}: {count}");
    }
}
