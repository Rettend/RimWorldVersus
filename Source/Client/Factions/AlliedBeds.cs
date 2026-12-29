using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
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
        if (bed.ForPrisoners)
            return !PlayerRelations.Pair(pawn.HostFaction, bed.Faction) &&
                (pawn.IsPrisoner || !PlayerRelations.Allied(pawn.Faction, bed.Faction));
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

    internal static bool CanChange(Building_Bed bed, Faction actor)
    {
        if (actor != bed.Faction && !Shared(bed, actor) || ForeignOwner(bed, actor)) return false;
        for (int i = 0; i < bed.SleepingSlotsCount; i++)
            if (bed.GetCurOccupant(i) is { } pawn && PlayerRelations.Pair(actor, CommandTarget.Owner(pawn)))
                return false;
        return true;
    }

    internal static bool SupportsOwnerType(Building_Bed bed) =>
        bed.def.building.bed_humanlike && !bed.ForHumanBabies;

    static bool CanChangeRoom(IEnumerable<Building_Bed> beds, BedOwnerType type, Faction actor, List<Building_Bed> pending)
    {
        foreach (var bed in beds)
        {
            if (!SupportsOwnerType(bed) || bed.ForOwnerType == type ||
                type != BedOwnerType.Prisoner && !bed.ForPrisoners) continue;
            if (bed.Faction != actor || !CanChange(bed, actor) || pending != null && !pending.Contains(bed))
                return false;
        }
        return true;
    }

    // The game expands prison changes to the whole room. Its captured list may be stale on replay.
    static bool CanChangeGroup(IEnumerable<Building_Bed> selected, BedOwnerType type, Faction actor,
        List<Building_Bed> pending = null)
    {
        HashSet<Room> checkedRooms = null;
        foreach (var bed in selected)
        {
            if (bed == null) return false;
            if (!SupportsOwnerType(bed)) continue;
            if (!bed.Spawned) return false;
            var room = bed.GetRoom();
            if (room == null) return false;
            if (bed.ForOwnerType == type) continue;
            if (bed.Faction != actor || !CanChange(bed, actor) ||
                type == BedOwnerType.Prisoner && !Building_Bed.RoomCanBePrisonCell(room)) return false;
            if ((checkedRooms ??= new()).Add(room) && !CanChangeRoom(room.ContainedBeds, type, actor, pending))
                return false;
        }
        return true;
    }

    static bool CanSelect(BedOwnerType type) =>
        CanChangeGroup(Find.Selector.SelectedObjects.OfType<Building_Bed>(), type, Multiplayer.RealPlayerFaction);

    static bool HasTypeChoice(Building_Bed bed)
    {
        if (Find.Selector.SelectedObjects.Count == 1)
            return !bed.ForPrisoners || CanSelect(BedOwnerType.Colonist);
        return CanSelect(BedOwnerType.Colonist) || CanSelect(BedOwnerType.Slave) || CanSelect(BedOwnerType.Prisoner);
    }

    [HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.GetGizmos))]
    static class BedControls
    {
        static void Postfix(Building_Bed __instance, ref IEnumerable<Gizmo> __result)
        {
            if (!PlayerRelations.Active || !PlayerRelations.Player(__instance.Faction)) return;
            var actor = Multiplayer.RealPlayerFaction;
            bool medical = CanChange(__instance, actor);
            bool owner = medical && actor == __instance.Faction;
            __result = __result.Where(g => g switch
            {
                Command_SetBedOwnerType => owner && HasTypeChoice(__instance),
                Command_Toggle toggle when toggle.hotKey == KeyBindingDefOf.Misc3 =>
                    owner && (toggle.Disabled || CanSelect(__instance.ForPrisoners ? BedOwnerType.Colonist : BedOwnerType.Prisoner)),
                Command_Toggle toggle when toggle.hotKey == KeyBindingDefOf.Misc2 => medical,
                _ => true
            });
        }
    }

    [HarmonyPatch(typeof(Command_SetBedOwnerType), nameof(Command_SetBedOwnerType.ProcessInput))]
    static class TypeMenu
    {
        static void Add(List<FloatMenuOption> options, FloatMenuOption option, BedOwnerType type)
        {
            if (!PlayerRelations.Active || CanSelect(type)) options.Add(option);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var add = AccessTools.Method(typeof(List<FloatMenuOption>), nameof(List<FloatMenuOption>.Add));
            BedOwnerType[] choices = [BedOwnerType.Colonist, BedOwnerType.Prisoner, BedOwnerType.Slave];
            int i = 0;
            foreach (var code in instructions)
            {
                if (!code.Calls(add)) yield return code;
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldc_I4, (int)choices[i++]).MoveLabelsFrom(code);
                    yield return CodeInstruction.Call(typeof(TypeMenu), nameof(Add));
                }
            }
            if (i != choices.Length) throw new InvalidOperationException("Unexpected bed owner menu options.");
        }
    }

    [HarmonyPatch]
    static class ChangeType
    {
        static MethodBase TargetMethod() => MpMethodUtil.GetLambda(typeof(Building_Bed),
            nameof(Building_Bed.SetBedOwnerTypeByInterface));

        static bool Prefix(List<Building_Bed> ___bedsToAffect, BedOwnerType ___ownerType)
        {
            if (!PlayerRelations.Active || TickPatch.currentExecutingCmdFaction is not { } actor) return true;
            ___bedsToAffect.RemoveAll(bed => bed != null && !SupportsOwnerType(bed));
            return CanChangeGroup(___bedsToAffect, ___ownerType, actor, ___bedsToAffect);
        }
    }

    // Room recalculation must convert every bed. Vanilla UnclaimBed only clears a pawn's main bed.
    [HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.ForPrisoners), MethodType.Setter)]
    static class PrisonRoom
    {
        static void Prefix(Building_Bed __instance, bool value)
        {
            if (!value || __instance.ForPrisoners || !PlayerRelations.Active || !PlayerRelations.Player(__instance.Faction) ||
                !SupportsOwnerType(__instance) ||
                Current.ProgramState != ProgramState.Playing && Scribe.mode != LoadSaveMode.Inactive) return;
            var owners = __instance.OwnersForReading;
            for (int i = owners.Count - 1; i >= 0; i--)
            {
                var pawn = owners[i];
                ModCompat.SensibleBeds.Forget(pawn, __instance);
                if (pawn.ownership.OwnedBed != __instance) __instance.CompAssignableToPawn.ForceRemovePawn(pawn);
            }
        }
    }

    [HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.Medical), MethodType.Setter)]
    static class ChangeMedical
    {
        static bool Prefix(Building_Bed __instance) =>
            !PlayerRelations.Active || !__instance.Spawned || !PlayerRelations.Player(__instance.Faction) ||
            TickPatch.currentExecutingCmdFaction is not { } actor || CanChange(__instance, actor);
    }
}
