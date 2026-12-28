using System.Collections.Generic;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(ITab_ContentsGenepackHolder), nameof(ITab_ContentsGenepackHolder.DoItemsLists))]
static class GeneBankOrders
{
    static bool Prefix(ITab_ContentsGenepackHolder __instance, Rect inRect, ref float curY)
    {
        if (Multiplayer.Client == null) return true;
        var bank = __instance.ContainerThing;
        var allowAll = bank.autoLoad;
        var rect = new Rect(inRect.x, inRect.y, inRect.width, 24f);
        Widgets.CheckboxLabeled(rect, "AllowAllGenepacks".Translate(), ref allowAll);
        if (Mouse.IsOver(rect)) Widgets.DrawHighlight(rect);
        TooltipHandler.TipRegionByKey(rect, "AllowAllGenepacksDesc");
        if (allowAll != bank.autoLoad) SetAllowAll(bank, allowAll);

        curY += 28f;
        __instance.ListContainedGenepacks(inRect, bank, ref curY);
        if (!bank.autoLoad)
        {
            __instance.ListGenepacksToLoad(inRect, bank, ref curY);
            __instance.ListGenepacksOnMap(inRect, bank, ref curY);
        }
        return false;
    }

    [SyncMethod]
    static void SetAllowAll(CompGenepackContainer bank, bool value)
    {
        if (bank?.parent?.Spawned != true || bank.autoLoad == value ||
            Factions.PlayerRelations.Active && bank.parent.Faction != TickPatch.currentExecutingCmdFaction) return;
        bank.autoLoad = value;
        foreach (var thing in bank.leftToLoad)
            if (thing is Genepack pack && pack.targetContainer == bank.parent)
                pack.targetContainer = null;
        bank.leftToLoad.Clear();
    }
}

[HarmonyPatch(typeof(ITab_ContentsGenepackHolder), nameof(ITab_ContentsGenepackHolder.ListGenepacksToLoad))]
static class GeneBankList
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        => instructions.MethodReplacer(AccessTools.Method(typeof(List<Thing>), "RemoveAt"),
            AccessTools.Method(typeof(GeneBankList), nameof(RemoveInvalid)));

    static void RemoveInvalid(List<Thing> list, int index)
    {
        if (Multiplayer.Client == null) list.RemoveAt(index);
    }
}

[HarmonyPatch(typeof(CompGenepackContainer), nameof(CompGenepackContainer.CompTickRare))]
static class PruneGeneBankOrders
{
    static void Prefix(CompGenepackContainer __instance)
    {
        if (Multiplayer.Client == null || __instance.leftToLoad == null) return;
        var bank = __instance.parent;
        for (int i = __instance.leftToLoad.Count - 1; i >= 0; --i)
        {
            var thing = __instance.leftToLoad[i];
            if (thing is Genepack { Destroyed: false, AutoLoad: true } pack && pack.MapHeld == bank.Map &&
                pack.targetContainer == bank) continue;
            if (thing is Genepack stale && stale.targetContainer == bank) stale.targetContainer = null;
            __instance.leftToLoad.RemoveAt(i);
        }
    }
}
