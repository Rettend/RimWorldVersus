using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class SensibleBeds
{
    private static FieldInfo preferred;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "SensibleBedOwnership.";
        var plan = new ModPatches(assembly, typeof(SensibleBeds));
        preferred = AccessTools.Field(assembly.GetType(root + "Utility", true), "preferredBeds")
            ?? throw new MissingFieldException("preferredBeds");
        plan.Add(root + "Utility", "AllAssignedBedsAndDeathrestCaskets", "static List`1(Pawn)", nameof(Beds));
        plan.Add(root + "Utility", "SetPreferredBed", "static Void(Pawn,Building_Bed)", nameof(Intercept));
        // Multi-assign loops until a slot opens, but synchronized unassigns only take effect later.
        plan.Add(root + "FloatMenuOptionProvider_AssignToAssignable", "GetSingleOptionFor",
            "FloatMenuOption(Thing,FloatMenuContext)", nameof(Single));
        plan.Add(root + "PatchUtility_JobGiver_GetRest", "TryFindComfortableGroundSleepSpotFor",
            "static Void(Pawn,IntVec3&)", nameof(SinglePlayer));
        plan.sync = AccessTools.Method(typeof(SensibleBeds), nameof(Choose));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static bool Single(Thing __0) => SinglePlayer() || __0.Faction == Multiplayer.RealPlayerFaction &&
        Find.Selector.SelectedPawns.Count == 1 && Find.Selector.SelectedPawns[0].Faction == __0.Faction;

    private static bool Beds(Pawn __0, ref List<Building_Bed> __result)
    {
        if (SinglePlayer()) return true;
        var owner = __0.HostFaction ?? __0.Faction;
        __result = Find.Maps.SelectMany(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Bed))
            .OfType<Building_Bed>().Where(b => b.Faction == owner && b.OwnersForReading.Contains(__0))
            .OrderBy(b => b.thingIDNumber).ToList();
        return false;
    }

    private static bool Intercept(Pawn __0, Building_Bed __1)
    {
        if (!Multiplayer.InInterface || Scribe.mode != LoadSaveMode.Inactive) return true;
        if (Find.Selector.SingleSelectedThing is Building_Bed selected && (__1 == null || selected == __1))
            Choose(__0, selected, __1 != null);
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Choose(Pawn pawn, Building_Bed bed, bool enable)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || pawn == null || pawn.Faction != actor || pawn.IsPrisoner ||
            bed is not { Spawned: true } || bed.Faction != actor || !bed.OwnersForReading.Contains(pawn)) return;
        var choices = (Dictionary<Pawn, Building_Bed>)preferred.GetValue(null);
        if (enable) choices[pawn] = bed;
        else if (choices.TryGetValue(pawn, out var previous) && previous == bed) choices.Remove(pawn);
    }
}
