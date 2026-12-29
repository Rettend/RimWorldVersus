using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Scenario), nameof(Scenario.GetFirstConfigPage))]
static class ColonyKitPages
{
    static void Postfix(Scenario __instance, Page __result)
    {
        if (!ColonyKits.Choosable(__instance)) return;
        var site = __result;
        while (site != null && site is not Page_SelectStartingSite) site = site.next;
        if (site?.next is not Page_ChooseIdeoPreset ideology || ideology.next is not Page_ConfigureStartingPawns pawns)
            return;

        var picker = new Page_ColonyKit { prev = site };
        site.next = picker;
        ideology.prev = picker;
        picker.chosen = kit =>
        {
            var faction = Faction.OfPlayer;
            ColonyKits.Set(faction, kit);
            Link(picker, ideology, pawns, kit);
            if (kit.Open) return;

            Find.IdeoManager.classicMode = false;
            foreach (var existing in Find.IdeoManager.IdeosListForReading)
                existing.initialPlayerIdeo = false;
            ColonyKits.AssignIdeology(faction, kit).initialPlayerIdeo = true;
            Find.IdeoManager.RemoveUnusedStartingIdeos();
            Find.Scenario.PostIdeoChosen();
        };
    }

    internal static void Link(Page picker, Page ideology, Page pawns, ColonyKitDef kit)
    {
        bool choose = kit.Open && ideology != null;
        picker.next = choose ? ideology : pawns;
        pawns.prev = choose ? ideology : picker;
    }
}

[HarmonyPatch(typeof(Page_ChooseIdeoPreset), nameof(Page_ChooseIdeoPreset.DoNext))]
static class KitIdeologyRequired
{
    static bool Prefix(Page_ChooseIdeoPreset __instance)
    {
        if (__instance.prev is not Page_ColonyKit ||
            __instance.presetSelection != Page_ChooseIdeoPreset.PresetSelection.Classic)
            return true;

        Messages.Message("MpVersusKitNeedsIdeology".Translate(), MessageTypeDefOf.RejectInput, historical: false);
        return false;
    }
}
