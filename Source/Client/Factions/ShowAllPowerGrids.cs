using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(SectionLayer_ThingsPowerGrid), nameof(SectionLayer_ThingsPowerGrid.TakePrintFrom))]
static class ShowAllPowerGrids
{
    static void Postfix(SectionLayer_ThingsPowerGrid __instance, Thing t)
    {
        if (PlayerRelations.Active && t is Building building && t.Faction != Faction.OfPlayer && PlayerRelations.Player(t.Faction))
            building.PrintForPowerGrid(__instance);
    }
}
