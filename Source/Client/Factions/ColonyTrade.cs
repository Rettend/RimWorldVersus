using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Multiplayer.Client.Util;
using RimWorld.Planet;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class AlliedHomeStock
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return MpMethodUtil.GetLambda(typeof(Pawn_TraderTracker), nameof(Pawn_TraderTracker.ColonyThingsWillingToBuy));
        yield return MpMethodUtil.GetLocalFunc(typeof(CaravanFormingUtility), nameof(CaravanFormingUtility.AllReachableColonyItems),
            localFunc: "IsValidCaravanItem");
    }

    static bool Home(Area area, IntVec3 cell)
    {
        if (area[cell]) return true;
        if (AlliedStorage.Current(area.Map) is not { } data) return false;
        foreach (var ally in data.allies)
            if (ally.areaManager.Home[cell]) return true;
        return false;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var indexer = AccessTools.Method(typeof(Area), "get_Item", [typeof(IntVec3)]);
        foreach (var code in instructions)
        {
            if (code.Calls(indexer))
            {
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.Method(typeof(AlliedHomeStock), nameof(Home));
            }
            yield return code;
        }
    }
}

[HarmonyPatch(typeof(Building_OrbitalTradeBeacon), nameof(Building_OrbitalTradeBeacon.AllPowered))]
static class ColonyBeacons
{
    static void Postfix(ref IEnumerable<Building_OrbitalTradeBeacon> __result)
    {
        if (!PlayerRelations.Active) return;
        var owner = Faction.OfPlayer;
        __result = __result.Where(b => b.Faction == owner || PlayerRelations.Allied(owner, b.Faction));
    }
}

[HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.PlayerSellableNow))]
static class ColonyStock
{
    internal static bool Usable(Thing thing) => thing.def.category == ThingCategory.Item
        ? NeutralItems.Owner(thing, Faction.OfPlayer) == null
        : Available(thing);

    internal static bool Available(Thing thing)
    {
        if (!PlayerRelations.Active) return true;
        var actor = Faction.OfPlayer;
        if (thing is Pawn pawn)
            return (pawn.IsPrisoner || pawn.IsSlave ? Captivity.Captor(pawn) : pawn.Faction) == actor;
        if (thing.def.category == ThingCategory.Item) return ItemOwnership.Stock(thing, actor);
        return !PlayerRelations.Pair(actor, thing.Faction) || PlayerRelations.Allied(actor, thing.Faction);
    }

    static bool Prefix(Thing t) => Available(t) && (!PlayerRelations.Active || !AlliedLoading.Committed(t, Faction.OfPlayer));
}

[HarmonyPatch]
static class RansomPayment
{
    static MethodBase TargetMethod() => MpMethodUtil.GetLambda(typeof(ChoiceLetter_RansomDemand),
        nameof(ChoiceLetter_RansomDemand.Choices), MethodType.Getter);

    static bool Prefix(ChoiceLetter_RansomDemand __instance) => !PlayerRelations.Active ||
        TradeUtility.ColonyHasEnoughSilver(__instance.map, __instance.fee);
}

[HarmonyPatch]
static class CorePayment
{
    static MethodBase TargetMethod() => MpMethodUtil.GetLambda(typeof(FactionDialogMaker), "RequestAICoreQuest");

    static bool Prefix(Map ___map) => !PlayerRelations.Active || TradeUtility.ColonyHasEnoughSilver(___map, 1500);
}

[HarmonyPatch(typeof(TradeUtility), nameof(TradeUtility.LaunchThingsOfType))]
static class ColonyPayments
{
    static IEnumerable<Thing> PaymentStock(ThingGrid grid, IntVec3 cell) =>
        grid.ThingsAt(cell).Where(t => ColonyStock.Available(t) &&
            (!PlayerRelations.Active || !AlliedLoading.Committed(t, Faction.OfPlayer)));

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(ThingGrid), nameof(ThingGrid.ThingsAt));
        var filtered = AccessTools.Method(typeof(ColonyPayments), nameof(PaymentStock));
        foreach (var instruction in instructions)
            yield return instruction.Calls(original) ? new CodeInstruction(System.Reflection.Emit.OpCodes.Call, filtered).MoveLabelsFrom(instruction) : instruction;
    }
}