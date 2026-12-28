using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class SettlementInventory
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string dialog = "NMeijer.SettlementInventory.Dialog_BuyableItems";
        var plan = new ModPatches(assembly, typeof(SettlementInventory));
        plan.Add(dialog, "get_CanShowInventory", "Boolean()", nameof(CanShow));
        plan.Add(dialog, "SetBuyableItemsInCategory", "Void(ThingCategoryDef)", change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.Planet.Settlement.get_Goods", 1,
                AccessTools.Method(typeof(SettlementInventory), nameof(Existing))));
        return plan;
    }

    private static bool CanShow(ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = PlayerRelations.Player(Multiplayer.RealPlayerFaction) && Faction.OfPlayer == Multiplayer.RealPlayerFaction &&
            CommsConsoleUtility.PlayerHasPoweredCommsConsole();
        return false;
    }

    private static IEnumerable<Thing> Existing(Settlement settlement) =>
        Multiplayer.Client == null ? settlement.Goods : settlement.trader?.stock?.InnerListForReading ?? [];
}
