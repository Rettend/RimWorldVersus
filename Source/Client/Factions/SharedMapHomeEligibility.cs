using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class SharedMapHomeEligibility
{
    internal static bool IsResidentHome(Map map)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true ||
            map == null || map.Disposed || map.info?.parent is not Settlement settlement ||
            map.IsPocketMap || settlement.def?.canBePlayerHome != true ||
            settlement.Faction?.IsPlayer != true || Find.Maps?.Contains(map) != true || Find.World == null)
            return false;

        // FactionRepeater changes OfPlayer for each simulation pass. The local
        // client's RealPlayerFaction must not affect either storyteller.
        var faction = Faction.OfPlayerSilentFail;
        if (faction?.IsPlayer != true || faction.defeated ||
            faction == Multiplayer.game.worldComp?.spectatorFaction || faction == settlement.Faction)
            return false;

        // Saved starts establish residence even while all colonists are away.
        // FactionMaps also includes visiting pawns, so it is deliberately not
        // used here. Existing saves/rejoins need no new state or migration.
        var starts = Find.World.GetComponent<SharedMapFactionStarts>()?.starts;
        if (starts == null)
            return false;

        for (int i = 0; i < starts.Count; i++)
        {
            var start = starts[i];
            if (start != null && start.factionId == faction.loadID && start.mapId == map.uniqueID)
                return true;
        }
        return false;
    }

    internal static bool SuppressForeignHome(Settlement settlement) =>
        Multiplayer.Client != null && Current.Game != null && Multiplayer.game?.gameComp?.multifaction == true &&
        settlement.Faction is { IsPlayer: true } owner && owner != Faction.OfPlayerSilentFail &&
        !IsResidentHome(settlement.Map);

    internal static IEnumerable<IncidentTargetTagDef> HomeTags(IEnumerable<IncidentTargetTagDef> tags)
    {
        bool hasHome = false;
        foreach (var tag in tags)
        {
            if (tag == IncidentTargetTagDefOf.Map_Misc)
                continue;
            if (tag == IncidentTargetTagDefOf.Map_PlayerHome)
            {
                if (hasHome)
                    continue;
                hasHome = true;
            }
            yield return tag;
        }
        if (!hasHome)
            yield return IncidentTargetTagDefOf.Map_PlayerHome;
    }
}

[HarmonyPatch(typeof(Map), nameof(Map.IsPlayerHome), MethodType.Getter)]
internal static class SharedMapHomeMapPatch
{
    internal static void Postfix(Map __instance, ref bool __result)
    {
        // Preserve vanilla ownership and gravship home recognition. Extend only
        // saved residents of a loaded, home-capable player settlement.
        if (!__result && SharedMapHomeEligibility.IsResidentHome(__instance))
            __result = true;
    }
}

[HarmonyPatch(typeof(Settlement), nameof(Settlement.IncidentTargetTags))]
internal static class SharedMapHomeSettlementTagsPatch
{
    internal static IEnumerable<IncidentTargetTagDef> Postfix(IEnumerable<IncidentTargetTagDef> __result, Settlement __instance)
    {
        if (Multiplayer.Client == null || Current.Game == null || !SharedMapHomeEligibility.IsResidentHome(__instance.Map))
            return __result;

        // Settlement computes its classification directly from its real owner,
        // not Map.IsPlayerHome. Replace the visiting-map classification while
        // retaining native/modded extra tags (e.g. ship reactor startup). This
        // also works if the existing Map_Misc filter has already removed it.
        return SharedMapHomeEligibility.HomeTags(__result);
    }
}
