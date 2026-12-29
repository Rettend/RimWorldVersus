using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class AlliedBeds
{
    internal static bool Shared(Building_Bed bed, Faction actor) =>
        AlliedJobs.LivingAllies(actor, bed.Faction) && bed.ForColonists && bed.def.building.bed_humanlike &&
        !bed.ForHumanBabies && bed.CompAssignableToPawn is not CompAssignableToPawn_DeathrestCasket;

    internal static bool Guest(Building_Bed bed, Pawn pawn) =>
        Shared(bed, pawn.Faction) && pawn.RaceProps.Humanlike && !pawn.IsSlave && !pawn.IsPrisoner && !pawn.IsSubhuman &&
        (pawn.DevelopmentalStage & (DevelopmentalStage.Newborn | DevelopmentalStage.Baby)) == 0 &&
        (pawn.HostFaction == null || pawn.Downed && PlayerRelations.Allied(pawn.Faction, pawn.HostFaction));

    internal static bool ForeignOwner(Building_Bed bed, Faction actor) =>
        bed.OwnersForReading.Exists(p => PlayerRelations.Pair(actor, CommandTarget.Owner(p)));

    internal static bool CanClaim(Building_Bed bed, Pawn pawn)
    {
        if (!PlayerRelations.Active || !PlayerRelations.Player(bed?.Faction)) return true;
        if (bed.ForPrisoners) return !PlayerRelations.Pair(pawn.HostFaction, bed.Faction);
        var actor = CommandTarget.Owner(pawn);
        if (!PlayerRelations.Player(actor)) return true;
        if (actor != bed.Faction && !Guest(bed, pawn)) return false;
        return SharedWorkRules.CanClaim(bed.IsOwner(pawn), bed.CompAssignableToPawn.HasFreeSlot,
            actor == bed.Faction, ForeignOwner(bed, actor));
    }

    internal static void Separate(Map map, Faction actor, Faction former)
    {
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Bed))
        {
            if (thing is not Building_Bed bed || bed.Faction != former) continue;
            foreach (var pawn in bed.OwnersForReading.Where(p => p.Faction == actor).ToList())
            {
                ModCompat.SensibleBeds.Forget(pawn, bed);
                bed.CompAssignableToPawn.TryUnassignPawn(pawn);
            }
        }
    }

    [HarmonyPatch(typeof(Pawn_Ownership), nameof(Pawn_Ownership.ClaimBedIfNonMedical))]
    static class Claim
    {
        static bool Prefix(Pawn ___pawn, Building_Bed newBed) => CanClaim(newBed, ___pawn);
    }

    [HarmonyPatch(typeof(RestUtility), nameof(RestUtility.CanUseBedNow))]
    static class Usable
    {
        static bool Prefix(Thing bedThing, Pawn sleeper, GuestStatus? guestStatusOverride)
        {
            if (bedThing is not Building_Bed bed || !PlayerRelations.Active) return true;
            if (guestStatusOverride == GuestStatus.Prisoner || sleeper.IsPrisoner)
                return !PlayerRelations.Pair(sleeper.HostFaction ?? Faction.OfPlayer, bed.Faction);
            return !PlayerRelations.Pair(sleeper.Faction, bed.Faction) || Guest(bed, sleeper);
        }
    }

    [HarmonyPatch(typeof(RestUtility), nameof(RestUtility.IsValidBedFor))]
    static class BedFaction
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return CodeInstruction.Call(typeof(BedFaction), nameof(Owner));
                }
                else yield return instruction;
            }
        }

        static Faction Owner(Thing thing, Pawn sleeper, Pawn traveler)
        {
            if (thing is Building_Bed bed && (bed.Faction == sleeper.Faction || Guest(bed, sleeper)) &&
                (traveler.Faction == sleeper.Faction || PlayerRelations.Allied(traveler.Faction, sleeper.Faction)))
                return traveler.Faction;
            return thing.Faction;
        }
    }

    // Keep the game's assignment, danger and bed-type order. Prefer home within each search.
    [HarmonyPatch]
    static class OwnFirst
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(RestUtility), nameof(RestUtility.FindBedFor),
                [typeof(Pawn), typeof(Pawn), typeof(bool), typeof(bool), typeof(GuestStatus?)]);
            yield return AccessTools.Method(typeof(RestUtility), nameof(RestUtility.FindPatientBedFor));
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var closest = AccessTools.Method(typeof(GenClosest), nameof(GenClosest.ClosestThingReachable));
            foreach (var instruction in instructions)
            {
                if (!instruction.Calls(closest)) yield return instruction;
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                    yield return CodeInstruction.Call(typeof(OwnFirst), nameof(Find));
                }
            }
        }

        static Thing Find(IntVec3 root, Map map, ThingRequest request, PathEndMode mode, TraverseParms traverse,
            float distance, Predicate<Thing> valid, IEnumerable<Thing> candidates, int min, int max, bool global,
            RegionType regions, bool ignoreForbidden, bool sources, Pawn sleeper)
        {
            var result = GenClosest.ClosestThingReachable(root, map, request, mode, traverse, distance, valid,
                candidates, min, max, global, regions, ignoreForbidden, sources);
            if (result is not Building_Bed bed || !Guest(bed, sleeper)) return result;
            return GenClosest.ClosestThingReachable(root, map, ThingRequest.ForDef(bed.def), mode, traverse,
                distance, t => t.Faction == sleeper.Faction && valid(t), candidates, min, max, global, regions,
                ignoreForbidden, sources) ?? result;
        }
    }

    [HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.GetBedRestFloatMenuOption))]
    static class MedicalOrder
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var faction = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            foreach (var instruction in instructions)
            {
                if (!instruction.Calls(faction)) yield return instruction;
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                    yield return CodeInstruction.Call(typeof(MedicalOrder), nameof(Owner));
                }
            }
        }

        static Faction Owner(Building_Bed bed, Pawn pawn) => Guest(bed, pawn) ? pawn.Faction : bed.Faction;
    }

    [HarmonyPatch(typeof(CompAssignableToPawn_Bed), "ShouldShowAssignmentGizmo")]
    static class Assignment
    {
        static void Postfix(CompAssignableToPawn_Bed __instance, ref bool __result)
        {
            if (!PlayerRelations.Active || __instance.parent is not Building_Bed bed) return;
            var actor = Multiplayer.RealPlayerFaction;
            if (PlayerRelations.Pair(actor, bed.Faction))
                __result = Shared(bed, actor) && !bed.Medical;
            if (__result && !__instance.HasFreeSlot && !bed.OwnersForReading.Exists(p => CommandTarget.Owner(p) == actor))
                __result = false;
        }
    }

    [HarmonyPatch(typeof(CompAssignableToPawn_Bed), nameof(CompAssignableToPawn_Bed.AssigningCandidates), MethodType.Getter)]
    static class Candidates
    {
        static void Postfix(CompAssignableToPawn_Bed __instance, ref IEnumerable<Pawn> __result)
        {
            if (!PlayerRelations.Active || __instance.parent is not Building_Bed bed) return;
            var actor = Faction.OfPlayer;
            __result = __result.Where(p => CommandTarget.Owner(p) == actor && CanClaim(bed, p));
        }
    }

    [HarmonyPatch(typeof(Dialog_AssignBuildingOwner), "DrawAssignedRow")]
    static class ShowOwn
    {
        static bool Prefix(CompAssignableToPawn ___assignable, Pawn pawn) =>
            !PlayerRelations.Active || ___assignable is not CompAssignableToPawn_Bed ||
            CommandTarget.Owner(pawn) == Multiplayer.RealPlayerFaction;
    }

    internal static bool CanChange(Building_Bed bed, Faction actor) =>
        (actor == bed.Faction || Shared(bed, actor)) && !ForeignOwner(bed, actor);

    [HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.GetGizmos))]
    static class BedControls
    {
        static void Postfix(Building_Bed __instance, ref IEnumerable<Gizmo> __result)
        {
            if (!PlayerRelations.Active || !PlayerRelations.Player(__instance.Faction)) return;
            var actor = Multiplayer.RealPlayerFaction;
            bool medical = CanChange(__instance, actor);
            if (medical && actor == __instance.Faction) return;
            __result = __result.Where(g => g is not Command_SetBedOwnerType &&
                !(g is Command_Toggle toggle && (toggle.hotKey == KeyBindingDefOf.Misc3 ||
                    !medical && toggle.hotKey == KeyBindingDefOf.Misc2)));
        }
    }

    [HarmonyPatch]
    static class ChangeType
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertySetter(typeof(Building_Bed), nameof(Building_Bed.Medical));
            yield return AccessTools.PropertySetter(typeof(Building_Bed), nameof(Building_Bed.ForOwnerType));
            yield return AccessTools.PropertySetter(typeof(Building_Bed), nameof(Building_Bed.ForPrisoners));
        }

        static bool Prefix(Building_Bed __instance, MethodBase __originalMethod) =>
            !PlayerRelations.Active || !__instance.Spawned || !PlayerRelations.Player(__instance.Faction) ||
            TickPatch.currentExecutingCmdFaction is not { } actor ||
            (actor == __instance.Faction || __originalMethod.Name == "set_Medical") && CanChange(__instance, actor);
    }
}
