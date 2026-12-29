using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(StorytellerComp_CategoryIndividualMTBByBiome), nameof(StorytellerComp_CategoryIndividualMTBByBiome.MakeIntervalIncidents))]
static class TravelEncounter
{
    static bool Prefix(IIncidentTarget target, ref IEnumerable<FiringIncident> __result)
    {
        if (target is not Caravan caravan || TravelGroups.Of(caravan) is not { } group) return true;
        if (group.Leader == caravan && !Waiting(group)) return true;
        __result = Enumerable.Empty<FiringIncident>();
        return false;
    }

    internal static bool Waiting(TravelGroup group)
    {
        foreach (var dialog in Multiplayer.WorldComp.worldDialogs)
            if (dialog.encounter && group.Members.Contains(dialog.caravan)) return true;
        return false;
    }

    internal static void Notify(Caravan caravan, string key)
    {
        if (TravelGroups.Of(caravan) is not { } group) return;
        foreach (var member in group.Members)
        {
            if (member == caravan) continue;
            FactionContext.Push(member.Faction);
            try
            {
                Find.LetterStack.ReceiveLetter("MpVersusTravelEncounter".Translate(), key.Translate(caravan.Label),
                    LetterDefOf.NeutralEvent, member);
            }
            finally { FactionContext.Pop(); }
        }
    }
}

[HarmonyPatch(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultThreatPointsNow))]
static class TravelThreat
{
    static float Wealth(IIncidentTarget target)
    {
        if (target is not Caravan caravan || TravelGroups.Of(caravan) is not { } group)
            return target.PlayerWealthForStoryteller;
        float wealth = 0;
        foreach (var member in group.Members)
        {
            FactionContext.Push(member.Faction);
            try { wealth += member.PlayerWealthForStoryteller; }
            finally { FactionContext.Pop(); }
        }
        return wealth;
    }

    static IEnumerable<Pawn> Pawns(IIncidentTarget target) =>
        target is Caravan caravan && TravelGroups.Of(caravan) is { } group
            ? Participants(group) : target.PlayerPawnsForStoryteller;

    static IEnumerable<Pawn> Participants(TravelGroup group)
    {
        // The storyteller checks IsFreeColonist and IsColonyMech in the current faction.
        foreach (var member in group.Members)
        {
            FactionContext.Push(member.Faction);
            try
            {
                foreach (var pawn in member.PlayerPawnsForStoryteller) yield return pawn;
            }
            finally { FactionContext.Pop(); }
        }
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        instructions.MethodReplacer(AccessTools.PropertyGetter(typeof(IIncidentTarget), nameof(IIncidentTarget.PlayerWealthForStoryteller)),
                AccessTools.Method(typeof(TravelThreat), nameof(Wealth)))
            .MethodReplacer(AccessTools.PropertyGetter(typeof(IIncidentTarget), nameof(IIncidentTarget.PlayerPawnsForStoryteller)),
                AccessTools.Method(typeof(TravelThreat), nameof(Pawns)));
}

[HarmonyPatch(typeof(Caravan), nameof(Caravan.Visibility), MethodType.Getter)]
static class TravelVisibility
{
    static void Postfix(Caravan __instance, ref float __result)
    {
        if (TravelGroups.Of(__instance) is { } group && group.Leader == __instance)
            __result = CaravanVisibilityCalculator.Visibility(group.Members.SelectMany(c => c.PawnsListForReading),
                __instance.pather.MovingNow);
    }
}

[HarmonyPatch(typeof(CaravanEnterMapUtility), nameof(CaravanEnterMapUtility.Enter),
    [typeof(Caravan), typeof(Map), typeof(Func<Pawn, IntVec3>), typeof(CaravanDropInventoryMode), typeof(bool)])]
static class TravelEntry
{
    static void Prefix(Caravan caravan, Map map, out Caravan[] __state)
    {
        __state = null;
        // A grav engine can make even an unclaimed quest site count as home.
        if (TravelGroups.Of(caravan) is not { } group || (map.Parent is not Site && map.IsPlayerHome) ||
            group.Leader != caravan && map.Parent is not CaravansBattlefield) return;
        __state = group.Members.Where(c => c != caravan && c.Tile == caravan.Tile).ToArray();
        foreach (var companion in __state) TravelGroups.Leave(companion);
    }

    static void Postfix(Map map, Func<Pawn, IntVec3> spawnCellGetter, bool draftColonists, Caravan[] __state)
    {
        if (__state == null) return;
        foreach (var companion in __state)
        {
            if (!companion.Spawned) continue;
            using var scope = new FactionMapScope(map, companion.Faction);
            CaravanEnterMapUtility.Enter(companion, map, spawnCellGetter, CaravanDropInventoryMode.DoNotDrop, draftColonists);
            Find.LetterStack.ReceiveLetter("MpVersusTravelArrival".Translate(),
                "MpVersusTravelEntered".Translate(map.Parent.Label), LetterDefOf.NeutralEvent, map.Parent);
        }
    }
}
