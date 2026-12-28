using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class SettlementInventory
{
    private static MethodInfo tabs, bottom;
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string dialog = "NMeijer.SettlementInventory.Dialog_BuyableItems";
        var plan = new ModPatches(assembly, typeof(SettlementInventory));
        plan.Add(dialog, "get_CanShowInventory", "Boolean()", nameof(CanShow));
        tabs = plan.Method(dialog, "CalculateTabs", "Void()");
        bottom = plan.Method(dialog, "DoBottomButtons", "Void(Rect)");
        plan.Add(dialog, "DoWindowContents", "Void(Rect)", nameof(Draw));
        plan.Add(dialog, "SetBuyableItemsInCategory", "Void(ThingCategoryDef)", change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.Planet.Settlement.get_Goods", 1,
                AccessTools.Method(typeof(SettlementInventory), nameof(Existing))));
        return plan;
    }

    private static bool Connected => PlayerRelations.Player(Multiplayer.RealPlayerFaction) &&
        Faction.OfPlayer == Multiplayer.RealPlayerFaction && CommsConsoleUtility.PlayerHasPoweredCommsConsole();

    private static bool Draw(Window __instance, Rect __0, Settlement ____settlement, List<TabRecord> ____tabs)
    {
        if (Multiplayer.Client == null) return true;
        var stock = ____settlement.trader?.stock;
        string status = !Connected ? "Your faction needs a powered comms console to view this settlement’s stock." :
            stock == null ? "Stock information is unavailable. Visit the settlement to trade." :
            stock.Count == 0 ? "This settlement has nothing for sale." : null;
        if (status == null)
        {
            if (____tabs.Count == 0) tabs.Invoke(__instance, null);
            return true;
        }
        Widgets.Label(__0.TopPartPixels(32f), "BuyableItemsTitle".Translate());
        __0.yMin += 40f;
        Widgets.Label(__0.TopPartPixels(90f), status);
        bottom.Invoke(__instance, [__0]);
        return false;
    }

    private static bool CanShow(ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = Connected;
        return false;
    }

    private static IEnumerable<Thing> Existing(Settlement settlement) =>
        Multiplayer.Client == null ? settlement.Goods : settlement.trader?.stock?.InnerListForReading ?? [];
}
