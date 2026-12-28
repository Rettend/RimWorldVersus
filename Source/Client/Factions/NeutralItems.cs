using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class NeutralItems
{
    internal static bool Neutral(Faction actor, Faction owner) => PlayerRelations.Pair(actor, owner) &&
        actor.RelationWith(owner, allowNull: true)?.kind == FactionRelationKind.Neutral;

    internal static Faction Owner(Thing item, Faction actor)
    {
        if (item?.def?.category != ThingCategory.Item || !PlayerRelations.Active) return null;
        var owner = LooseItemWealth.Owner(item);
        return owner != null && Neutral(actor, owner) ? owner : null;
    }

    internal static bool Blocked(Job job, Faction actor, bool queues = true)
    {
        if (job == null || !PlayerRelations.Active || !PlayerRelations.Player(actor)) return false;
        if (Owner(job.targetA.Thing, actor) != null || Owner(job.targetB.Thing, actor) != null ||
            Owner(job.targetC.Thing, actor) != null) return true;
        if (job.placedThings != null)
            foreach (var ingredient in job.placedThings)
                if (ingredient?.Count > 0 && Owner(ingredient.thing, actor) != null) return true;
        if (!queues) return false;
        if (job.targetQueueA != null)
            foreach (var target in job.targetQueueA)
                if (Owner(target.Thing, actor) != null) return true;
        if (job.targetQueueB != null)
            foreach (var target in job.targetQueueB)
                if (Owner(target.Thing, actor) != null) return true;
        return false;
    }

    internal static void Peace(List<AllianceGroups.Change> changes)
    {
        if (changes == null || !changes.Exists(c => c.After == FactionRelationKind.Neutral)) return;
        foreach (var map in Find.Maps)
        {
            if (map.MpComp() is not { } comp) continue;
            foreach (var data in comp.Residents)
            {
                var actor = data.colony ?? Find.FactionManager.GetById(data.factionId);
                if (!PlayerRelations.Player(actor) || !changes.Exists(c => c.After == FactionRelationKind.Neutral &&
                    (c.A == actor.loadID || c.B == actor.loadID))) continue;
                if (!comp.customFactionData.TryGetValue(actor.loadID, out var permissions)) continue;
                using var scope = new FactionMapScope(map, actor);
                foreach (var item in map.listerThings.AllThings)
                {
                    if (Owner(item, actor) is not { } owner ||
                        !changes.Exists(c => c.After == FactionRelationKind.Neutral &&
                            (c.A == actor.loadID && c.B == owner.loadID || c.B == actor.loadID && c.A == owner.loadID))) continue;
                    permissions.SetAllowed(item, false);
                    map.listerHaulables.Check(item);
                    map.listerMergeables.Check(item);
                    (item as ThingWithComps)?.compForbiddable?.UpdateOverlayHandle();
                }
                AlliedLoading.Separate(map, actor);
                foreach (var pawn in map.mapPawns.SpawnedPawnsInFaction(actor).OrderBy(p => p.thingIDNumber).ToList())
                {
                    if (pawn.jobs == null) continue;
                    pawn.jobs.jobQueue.RemoveAll(pawn, job => Blocked(job, actor));
                    if (Blocked(pawn.CurJob, actor))
                        pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
                }
            }
        }
    }

    internal static string Reason(Faction owner) => "MpVersusBelongsTo".Translate(owner.Name);

    [HarmonyPatch(typeof(InspectPaneFiller), nameof(InspectPaneFiller.DrawInspectString))]
    static class Inspect
    {
        static void Prefix(ref string str)
        {
            if (DrawInspectPaneStringMarker.drawingFor is Thing thing &&
                Owner(thing, Multiplayer.RealPlayerFaction) is { } owner)
                str = str.NullOrEmpty() ? Reason(owner) : str + "\n" + Reason(owner);
        }
    }

    [HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.CompGetGizmosExtra))]
    static class Allow
    {
        static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, CompForbiddable __instance)
        {
            var owner = Owner(__instance.parent, Multiplayer.RealPlayerFaction);
            foreach (var gizmo in __result)
            {
                if (owner != null && gizmo is Command_Toggle) gizmo.Disable(Reason(owner));
                yield return gizmo;
            }
        }
    }

    [HarmonyPatch(typeof(Designator_Unforbid), nameof(Designator_Unforbid.CanDesignateThing))]
    static class Designate
    {
        static void Postfix(Thing t, ref AcceptanceReport __result)
        {
            if (__result.Accepted && Owner(t, Faction.OfPlayer) is { } owner) __result = Reason(owner);
        }
    }

    [HarmonyPatch(typeof(Designator_Unforbid), nameof(Designator_Unforbid.CanDesignateCell))]
    static class Cell
    {
        static void Postfix(Designator_Unforbid __instance, IntVec3 c, ref AcceptanceReport __result)
        {
            if (__result.Accepted || !PlayerRelations.Active || !c.InBounds(__instance.Map) || c.Fogged(__instance.Map)) return;
            foreach (var thing in c.GetThingList(__instance.Map))
                if (Owner(thing, Faction.OfPlayer) is { } owner)
                {
                    __result = Reason(owner);
                    return;
                }
        }
    }

    [HarmonyPatch(typeof(FloatMenuMakerMap), "GetProviderOptions")]
    static class Orders
    {
        static void Prefix(FloatMenuContext context, List<FloatMenuOption> options)
        {
            if (!PlayerRelations.Active) return;
            var clicked = context.ClickedThings;
            for (int i = clicked.Count - 1; i >= 0; i--)
            {
                if (Owner(clicked[i], context.FirstSelectedPawn.Faction) is not { } owner) continue;
                options.Add(new FloatMenuOption(Reason(owner), null));
                clicked.RemoveAt(i);
            }
        }
    }

    [HarmonyPatch(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden), typeof(Thing), typeof(Pawn))]
    static class Forced
    {
        static bool Protected(Thing thing, Pawn pawn) => Owner(thing, pawn.Faction) != null;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var cares = AccessTools.Method(typeof(ForbidUtility), nameof(ForbidUtility.CaresAboutForbidden));
            bool check = false;
            foreach (var code in instructions)
            {
                if (check && code.opcode == OpCodes.Ldc_I4_0)
                {
                    check = false;
                    yield return CodeInstruction.LoadArgument(0).MoveLabelsFrom(code);
                    yield return CodeInstruction.LoadArgument(1);
                    yield return CodeInstruction.Call(typeof(Forced), nameof(Protected));
                    continue;
                }
                if (code.Calls(cares)) check = true;
                yield return code;
            }
        }
    }

    [HarmonyPatch]
    static class Reservations
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ReservationManager), nameof(ReservationManager.CanReserve));
            yield return AccessTools.Method(typeof(ReservationManager), nameof(ReservationManager.CanReserveStack));
        }

        static bool Prefix(Pawn claimant, LocalTargetInfo target) => Owner(target.Thing, claimant?.Faction) == null;
    }

    [HarmonyPatch(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry), typeof(Thing), typeof(int), typeof(bool))]
    static class Carry
    {
        static bool Prefix(Pawn_CarryTracker __instance, Thing item)
        {
            if (!PlayerRelations.Active) return true;
            return Owner(item, __instance.pawn.Faction) == null &&
                (__instance.CarriedThing is not { } held || held.CanStackWith(item));
        }
    }

    [HarmonyPatch(typeof(JobDriver), "TryActuallyStartNextToil")]
    static class NextToil
    {
        static bool Prefix(JobDriver __instance)
        {
            if (!PlayerRelations.Active || __instance.job == null || __instance.pawn.CurJob != __instance.job ||
                !Blocked(__instance.job, __instance.pawn.Faction, queues: false)) return true;
            __instance.EndJobWith(JobCondition.Incompletable);
            return false;
        }
    }
}
