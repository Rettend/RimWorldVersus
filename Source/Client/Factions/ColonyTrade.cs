using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Building_OrbitalTradeBeacon), nameof(Building_OrbitalTradeBeacon.AllPowered))]
static class ColonyBeacons
{
    static void Postfix(ref IEnumerable<Building_OrbitalTradeBeacon> __result)
    {
        if (!PlayerRelations.Active) return;
        var owner = Faction.OfPlayer;
        __result = __result.Where(b => b.Faction == owner);
    }
}

[HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.PlayerSellableNow))]
static class ColonyStock
{
    internal static bool Available(Thing thing)
    {
        if (!PlayerRelations.Active) return true;
        var actor = Faction.OfPlayer;
        if (thing is Pawn pawn)
            return (pawn.IsPrisoner ? pawn.HostFaction : pawn.Faction) == actor;
        if (thing.GetInnerIfMinified().Faction is { IsPlayer: true } owner && owner != actor)
            return false;
        if (!thing.Spawned || thing.def.category != ThingCategory.Item) return true;

        var factions = thing.Map.MpComp().factionData;
        if (!factions.ContainsKey(actor.loadID)) return false;
        int stockOwner = LooseItemWealth.Owner(thing.Position, factions.Values, actor.loadID);
        return stockOwner < 0 || stockOwner == actor.loadID;
    }

    static bool Prefix(Thing t) => Available(t);
}

[HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.LaunchThingsOfType))]
static class ColonyPayments
{
    static IEnumerable<Thing> PaymentStock(ThingGrid grid, IntVec3 cell) =>
        grid.ThingsAt(cell).Where(ColonyStock.Available);

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(ThingGrid), nameof(ThingGrid.ThingsAt));
        var filtered = AccessTools.Method(typeof(ColonyPayments), nameof(PaymentStock));
        foreach (var instruction in instructions)
            yield return instruction.Calls(original) ? new CodeInstruction(System.Reflection.Emit.OpCodes.Call, filtered).MoveLabelsFrom(instruction) : instruction;
    }
}