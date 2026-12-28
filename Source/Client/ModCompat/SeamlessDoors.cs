using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class SeamlessDoors
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(SeamlessDoors));
        const string component = "SeamlessDoors.MapComponent_DoorFloor";
        plan.Add(component, "ManageProxyTerrain", "Void(HashSet`1)", prefix: nameof(SinglePlayer));
        plan.Add(component, "BuildDrawCallsForDoor", "Void(Building_Door)", change: il =>
        {
            int index = il.FindIndex(i => i.opcode == OpCodes.Ldfld && i.operand is FieldInfo { Name: "autoProxy" });
            if (index < 3 || !il[index - 3].Calls(AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.TerrainAt), [typeof(IntVec3)])) ||
                !il[index - 2].IsStloc())
                throw new InvalidOperationException("Seamless Doors terrain lookup changed");
            il.Insert(index + 1, CodeInstruction.LoadLocal(il[index - 2].LocalIndex()));
            il.Insert(index + 2, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SeamlessDoors), nameof(Proxy))));
        });
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Proxy(bool value, TerrainDef terrain) => value && (SinglePlayer() || terrain is { layerable: false });
}
