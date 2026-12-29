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
    private static Func<ChairSettings> chairs;

    private sealed class ChairSettings : IExposable
    {
        internal bool enabled = true;
        public void ExposeData() => Scribe_Values.Look(ref enabled, "sleepInChairs", true);
    }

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
            "FloatMenuOption(Thing,FloatMenuContext)", nameof(Owned), nameof(Multiple));
        var sleep = assembly.GetType(root + "SensibleBedOwnershipSettings", true).GetField("SleepInChairs")
            ?? throw new MissingFieldException("SleepInChairs");
        chairs = HostSettings.Register("mpBedChairs", () => new ChairSettings { enabled = (bool)sleep.GetValue(null) },
            () => new ChairSettings());
        const string rest = root + "PatchUtility_JobGiver_GetRest";
        plan.Add(rest, "TryFindComfortableGroundSleepSpotFor", "static Void(Pawn,IntVec3&)",
            reads: [new(sleep, 1, AccessTools.Method(typeof(SensibleBeds), nameof(Sleep)))]);
        plan.Add(rest + "+<>c__DisplayClass0_0", "<TryFindComfortableGroundSleepSpotFor>b__0",
            "Boolean(IntVec3)", nameof(Chair));
        foreach (var claim in new[] { nameof(Pawn_Ownership.ClaimBedIfNonMedical), nameof(Pawn_Ownership.ClaimDeathrestCasket) })
        {
            plan.Native(typeof(Pawn_Ownership), claim, nameof(AllowClaim));
            plan.Add(root + "Patch_Pawn_Ownership_" + claim, "Prefix", "static Void(Building_Bed,Pawn)", nameof(AllowEviction));
        }
        plan.Add(root + "Patch_CompAssignableToPawn", "Postfix",
            "static IEnumerable`1(IEnumerable`1,CompAssignableToPawn)", nameof(ExtraControls));
        plan.Add(root + "Patch_CompAssignableToPawn_Bed_TryUnassignPawn", "Prefix",
            "static Boolean(CompAssignableToPawn_Bed,List`1&,Pawn,Boolean)", nameof(DeferRemoval));
        plan.Add(root + "Patch_CompAssignableToPawn_DeathrestCasket_TryUnassignPawn", "Prefix",
            "static Boolean(CompAssignableToPawn_DeathrestCasket,Pawn)", nameof(DeferRemoval));
        plan.sync = AccessTools.Method(typeof(SensibleBeds), nameof(Choose));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static bool Sleep(bool local) => SinglePlayer() ? local : chairs().enabled;

    private static bool Chair(Pawn ___pawn, IntVec3 __0)
    {
        if (SinglePlayer()) return true;
        var owner = __0.GetEdifice(___pawn.Map)?.Faction;
        return !PlayerRelations.Player(owner) || owner == (___pawn.HostFaction ?? ___pawn.Faction);
    }

    private static bool DeferRemoval(ref bool __result)
    {
        if (!Multiplayer.InInterface) return true;
        __result = Multiplayer.ShouldSync;
        return false;
    }

    private static bool AllowClaim(Pawn_Ownership __instance, Building_Bed __0) => AllowEviction(__0, __instance.pawn);

    private static bool AllowEviction(Building_Bed __0, Pawn __1)
    {
        if (SinglePlayer() || !PlayerRelations.Player(__0.Faction)) return true;
        return AlliedBeds.CanClaim(__0, __1);
    }

    private static bool ExtraControls(IEnumerable<Gizmo> __0, CompAssignableToPawn __1, ref IEnumerable<Gizmo> __result)
    {
        if (SinglePlayer() || __1.parent is not Building_Bed bed ||
            !AlliedBeds.ForeignOwner(bed, Multiplayer.RealPlayerFaction)) return true;
        __result = __0;
        return false;
    }

    private static bool Owned(Thing __0)
    {
        if (SinglePlayer()) return true;
        var actor = Multiplayer.RealPlayerFaction;
        var pawns = Find.Selector.SelectedPawns;
        if (pawns.Any(p => p.Faction != actor || p.IsPrisoner)) return false;
        if (__0 is not Building_Bed bed) return __0.Faction == actor && pawns.Count == 1;
        if (bed.Faction != actor && !AlliedBeds.Shared(bed, actor)) return false;
        if (AlliedBeds.ForeignOwner(bed, actor) && pawns.Count > 1) return false;
        return pawns.All(p => AlliedBeds.CanClaim(bed, p));
    }

    internal static void Forget(Pawn pawn, Building_Bed bed)
    {
        if (preferred?.GetValue(null) is Dictionary<Pawn, Building_Bed> choices &&
            choices.TryGetValue(pawn, out var current) && current == bed) choices.Remove(pawn);
    }

    private static void Multiple(Thing __0, FloatMenuOption __result)
    {
        if (SinglePlayer() || __0 is not Building_Bed bed || __result?.action == null ||
            Find.Selector.SelectedPawns.Count < 2) return;
        var comp = bed.CompAssignableToPawn;
        var selected = Find.Selector.SelectedPawns.Where(p => comp.AssigningCandidates.Contains(p) && comp.CanAssignTo(p))
            .OrderBy(p => p.thingIDNumber).ToArray();
        if (selected.Length >= 2) __result.action = () => Choose(selected, bed, false);
    }

    private static bool Beds(Pawn __0, ref List<Building_Bed> __result)
    {
        if (SinglePlayer()) return true;
        var owner = __0.HostFaction ?? __0.Faction;
        __result = Find.Maps.SelectMany(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Bed))
            .OfType<Building_Bed>().Where(b => b.OwnersForReading.Contains(__0) && (b.Faction == owner || AlliedBeds.Guest(b, __0)))
            .OrderBy(b => b.thingIDNumber).ToList();
        return false;
    }

    private static bool Intercept(Pawn __0, Building_Bed __1)
    {
        if (!Multiplayer.InInterface || Scribe.mode != LoadSaveMode.Inactive) return true;
        if (Find.Selector.SingleSelectedThing is Building_Bed selected && (__1 == null || selected == __1))
            Choose([__0], selected, __1 != null);
        return false;
    }

    private static void Assign(Building_Bed bed, Pawn[] pawns, Faction actor)
    {
        var comp = bed.CompAssignableToPawn;
        if (comp == null || pawns.Length > comp.TotalSlots || pawns.Distinct().Count() != pawns.Length ||
            pawns.Any(p => p.Map != bed.Map || !comp.AssigningCandidates.Contains(p) || !comp.CanAssignTo(p) || comp.IdeoligionForbids(p) ||
                pawns.Any(other => other != p && !BedUtility.WillingToShareBed(p, other)))) return;
        var assigned = comp.AssignedPawnsForReading;
        if (assigned.Any(p => p.Faction != actor || p.IsPrisoner ||
                !AlliedBeds.CanClaim(bed, p))) return;
        int remove = assigned.Count + pawns.Count(p => !assigned.Contains(p)) - comp.TotalSlots;
        foreach (var old in assigned.Where(p => !pawns.Contains(p)).Reverse().Take(remove).ToList())
            comp.TryUnassignPawn(old);
        foreach (var pawn in pawns)
            if (!assigned.Contains(pawn) && comp.HasFreeSlot) comp.TryAssignPawn(pawn);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Choose(Pawn[] pawns, Building_Bed bed, bool enable)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || bed is not { Spawned: true, Medical: false } ||
            bed.Faction != actor && !AlliedBeds.Shared(bed, actor) ||
            pawns.NullOrEmpty() || pawns.Any(p => p == null || p.Dead || p.Faction != actor || p.IsPrisoner)) return;
        if (pawns.Length > 1)
        {
            Assign(bed, pawns, actor);
            return;
        }
        var pawn = pawns[0];
        if (!bed.OwnersForReading.Contains(pawn)) return;
        var choices = (Dictionary<Pawn, Building_Bed>)preferred.GetValue(null);
        if (enable) choices[pawn] = bed;
        else if (choices.TryGetValue(pawn, out var previous) && previous == bed) choices.Remove(pawn);
    }
}
