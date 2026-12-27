using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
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
        plan.Add(Job, Callback + "11", "Void()", prefix: nameof(Finish), finalizer: nameof(Leave),
            change: il => ModPatches.Replace(il, OpCodes.Callvirt, "Verse.Thing.get_Map", 1,
                AccessTools.Method(typeof(Deconstruction), nameof(OriginalMap))), reads: [Roof(2), build]);
        plan.Add(Flood, Callback + "12", "Boolean(IntVec3)", reads: [Roof(1)]);
        plan.Add(Flood, Callback + "13", "Void(IntVec3)", reads: [Roof(1), build]);
        return plan;
    }

    private static void RoofCheck(Pawn __0, ref bool __result)
    {
        if (!JobSetup.Matches(__0)) return;
        var choices = JobSetup.For(JobSetup.current);
        JobSetup.Remember(ref choices.roofs, ref __result);
        if (!__result || choices.roofMap >= 0 || __0.Faction is not { IsPlayer: true } owner ||
            Find.Maps is not { } maps || __0.mapIndexOrState < 0 || __0.mapIndexOrState >= maps.Count || __0.Map is not { } map) return;
        choices.roofMap = map.uniqueID;
        choices.roofOwner = owner.loadID;
    }

    [ThreadStatic] private static FactionMapData current;

    private static bool Enter(JobDriver _____instance, out (FactionMapData previous, NativeMapIncidentState.MapManagersScope scope) __state)
    {
        __state = (current, null);
        if (Multiplayer.Client == null) return true;
        var pawn = _____instance?.pawn;
        if (pawn?.Map is not { } map || pawn.Faction is not { IsPlayer: true } owner) return false;
        var saved = JobSetup.For(_____instance);
        saved.roofMap = map.uniqueID;
        saved.roofOwner = owner.loadID;
        return Select(map, owner, ref __state);
    }

    private static Map OriginalMap(Thing pawn) => Multiplayer.Client == null ? pawn.Map : current.map;

    private static bool Finish(JobDriver _____instance, out (FactionMapData previous, NativeMapIncidentState.MapManagersScope scope) __state)
    {
        __state = (current, null);
        if (Multiplayer.Client == null) return true;
        if (_____instance?.job?.targetA.Thing == null) return false;
        var saved = JobSetup.For(_____instance);
        var map = Find.Maps.Find(m => m.uniqueID == saved.roofMap);
        return Select(map, Find.FactionManager.GetById(saved.roofOwner), ref __state);
    }

    private static bool Select(Map map, RimWorld.Faction owner,
        ref (FactionMapData previous, NativeMapIncidentState.MapManagersScope scope) state)
    {
        if (owner == null || map?.MpComp() is not { } comp ||
            !comp.factionData.TryGetValue(owner.loadID, out var data)) return false;

        state.scope = NativeMapIncidentState.EnterMapManagers(map, owner);
        if (state.scope == null) return false;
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