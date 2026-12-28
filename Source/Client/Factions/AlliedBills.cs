using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class AlliedBills
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Bill_Production), nameof(Bill_Production.ShouldDoNow));
        yield return AccessTools.Method(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted));
    }

    static void Prefix(Bill_Production __instance, ref (FactionMapScope scope, bool paused) __state)
    {
        __state.paused = __instance.paused;
        if (!PlayerRelations.Active || __instance.billStack?.billGiver is not Building { Spawned: true } table ||
            table.Faction == Faction.OfPlayer || !PlayerRelations.Player(table.Faction)) return;
        __state = (new FactionMapScope(table.Map, table.Faction), __instance.paused);
    }

    static void Finalizer(Bill_Production __instance, (FactionMapScope scope, bool paused) __state)
    {
        __state.scope?.Dispose();
        if (Multiplayer.InInterface) __instance.paused = __state.paused;
    }

    internal static void CleanBindings(Map map)
    {
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.PotentialBillGiver))
            if (thing is Building_WorkTable table)
                foreach (var bill in table.BillStack.Bills)
                    if (bill is Bill_ProductionWithUft { BoundUft: { } item } production && production.BoundWorker == null)
                        _ = item.BoundBill;
    }

    [HarmonyPatch(typeof(Bill_ProductionWithUft), nameof(Bill_ProductionWithUft.BoundWorker), MethodType.Getter)]
    static class Worker
    {
        static void Prefix(UnfinishedThing ___boundUftInt, out UnfinishedThing __state) =>
            __state = Multiplayer.InInterface ? ___boundUftInt : null;

        static void Finalizer(ref UnfinishedThing ___boundUftInt, UnfinishedThing __state)
        {
            if (__state != null) ___boundUftInt = __state;
        }
    }

    [HarmonyPatch(typeof(UnfinishedThing), nameof(UnfinishedThing.BoundBill), MethodType.Getter)]
    static class Binding
    {
        static void Prefix(Bill_ProductionWithUft ___boundBillInt, out Bill_ProductionWithUft __state) =>
            __state = Multiplayer.InInterface ? ___boundBillInt : null;

        static void Finalizer(ref Bill_ProductionWithUft ___boundBillInt, Bill_ProductionWithUft __state)
        {
            if (__state != null) ___boundBillInt = __state;
        }
    }

    internal static bool Accessible(ISlotGroup slot, Faction actor) => slot switch
    {
        SlotGroup group => CommandTarget.Shared(group.parent, actor),
        StorageGroup storage => CommandTarget.Shared(storage, actor),
        _ => true
    };

    [HarmonyPatch(typeof(Toils_Recipe), nameof(Toils_Recipe.FinishRecipeAndStartStoringProduct))]
    static class ProductCount
    {
        static void Postfix(Toil __result)
        {
            if (!PlayerRelations.Active) return;
            __result.AddFinishAction(() =>
            {
                var actor = __result.actor;
                if (actor.CurJob?.bill is not Bill_Production bill || bill.repeatMode != BillRepeatModeDefOf.TargetCount ||
                    bill.billStack?.billGiver is not Building { Spawned: true } table ||
                    !PlayerRelations.Allied(actor.Faction, table.Faction)) return;
                using var scope = new FactionMapScope(table.Map, table.Faction);
                table.Map.resourceCounter.UpdateResourceCounts();
            });
        }
    }

    [HarmonyPatch(typeof(RecipeWorkerCounter), nameof(RecipeWorkerCounter.CountValidThing))]
    static class Stock
    {
        static bool Prefix(Thing thing)
        {
            if (!PlayerRelations.Active) return true;
            if (!ItemOwnership.Stock(thing, Faction.OfPlayer)) return false;
            if (thing.SpawnedParentOrMe is not { } root || thing == root) return true;
            if (root is Pawn carrier) return carrier.Faction == Faction.OfPlayer ||
                PlayerRelations.Allied(Faction.OfPlayer, carrier.Faction);
            return ColonyStock.Available(root);
        }
    }

    [HarmonyPatch(typeof(RecipeWorkerCounter), nameof(RecipeWorkerCounter.GetCarriedCount))]
    static class Carried
    {
        static void Postfix(RecipeWorkerCounter __instance, Bill_Production bill, ThingDef prodDef, ref int __result)
        {
            if (AlliedStorage.Current(bill.Map) is not { allies.Length: > 0 } data) return;
            foreach (var ally in data.allies)
                foreach (var pawn in bill.Map.mapPawns.SpawnedPawnsInFaction(ally.colony))
                    if (pawn.carryTracker?.CarriedThing is { } item &&
                        __instance.CountValidThing(item.GetInnerIfMinified(), bill, prodDef)) __result += item.stackCount;
        }
    }

    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.IsZoneValid))]
    static class Stockpiles
    {
        static bool Prefix(Bill_Production __instance, Zone_Stockpile zone, ref bool __result)
        {
            if (!PlayerRelations.Active || zone == null || __instance.Map is not { } map ||
                zone.zoneManager == map.zoneManager) return true;
            __result = map.haulDestinationManager.AllGroupsListForReading.Contains(zone.GetSlotGroup());
            return false;
        }
    }

    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted))]
    static class Notice
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Messages) &&
                    method.Name == nameof(Messages.Message))
                    instruction.operand = AccessTools.Method(typeof(Notice), nameof(Complete));
                yield return instruction;
            }
        }

        static void Complete(string text, LookTargets targets, MessageTypeDef type, bool historical)
        {
            if (!PlayerRelations.Active || Multiplayer.RealPlayerFaction == Faction.OfPlayer)
                Messages.Message(text, targets, type, historical);
        }
    }
}
