using System;
using System.Collections.Generic;
using System.Reflection;
using Multiplayer.Client.Factions;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class Deconstruction
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string Mod = "SmartDeconstruct.SmartDeconstructMod";
        const string Job = Mod + "+<>c__DisplayClass11_0";
        const string Flood = Mod + "+<>c__DisplayClass11_3";
        const string Callback = "<CheckForRoofsBeforeJob>b__";
        var plan = new ModPatches(assembly, typeof(Deconstruction));
        ModPatches.Read Roof(int count) => plan.Filter(Mod, "tempRoofCells", count, nameof(RoofCells));
        var build = plan.Filter(Mod, "tempBuildRoofCells", 1, nameof(BuildCells));

        var driver = assembly.GetType(Job, true).GetField("__instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (driver?.FieldType.FullName != typeof(JobDriver).FullName) throw new MissingFieldException(Job, "__instance");
        plan.Add(Mod, "shouldApply", "static Boolean(Pawn,Boolean,Boolean)", postfix: nameof(RoofCheck));
        plan.Add(Job, Callback + "0", "Void()", prefix: nameof(Enter), finalizer: nameof(Leave), reads: [Roof(3), build]);
        plan.Add(Job, Callback + "11", "Void()", prefix: nameof(Enter), finalizer: nameof(Leave), reads: [Roof(2), build]);
        plan.Add(Flood, Callback + "12", "Boolean(IntVec3)", reads: [Roof(1)]);
        plan.Add(Flood, Callback + "13", "Void(IntVec3)", reads: [Roof(1), build]);
        return plan;
    }

    private static void RoofCheck(Pawn __0, ref bool __result)
    {
        if (JobSetup.Matches(__0)) JobSetup.Remember(ref JobSetup.For(JobSetup.current).roofs, ref __result);
    }

    [ThreadStatic] private static FactionMapData current;

    private static bool Enter(JobDriver _____instance, out (FactionMapData previous, NativeMapIncidentState.MapManagersScope scope) __state)
    {
        __state = (current, null);
        if (Multiplayer.Client == null) return true;
        var pawn = _____instance?.pawn;
        if (pawn?.Map is not { } map || pawn.Faction is not { IsPlayer: true } owner ||
            map.MpComp() is not { } comp || !comp.factionData.TryGetValue(owner.loadID, out var data)) return false;

        __state.scope = NativeMapIncidentState.EnterMapManagers(map, owner);
        if (__state.scope == null) return false;
        current = data;
        return true;
    }

    private static void Leave((FactionMapData previous, NativeMapIncidentState.MapManagersScope scope) __state)
    {
        current = __state.previous;
        __state.scope?.Dispose();
    }

    private static List<IntVec3> RoofCells(List<IntVec3> original) =>
        Multiplayer.Client == null ? original : current.tempRoofCells;

    private static List<IntVec3> BuildCells(List<IntVec3> original) =>
        Multiplayer.Client == null ? original : current.tempBuildRoofCells;
}