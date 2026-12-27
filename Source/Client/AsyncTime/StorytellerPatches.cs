using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.AsyncTime;

[HarmonyPatch]
public class StorytellerTickPatch
{
    public static bool updating;

    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Storyteller), nameof(Storyteller.StorytellerTick));
        yield return AccessTools.Method(typeof(StoryWatcher), nameof(StoryWatcher.StoryWatcherTick));
    }

    static bool Prefix()
    {
        updating = true;
        return Multiplayer.Client == null || Multiplayer.Ticking;
    }

    static void Finalizer() => updating = false;
}

[HarmonyPatch(typeof(Storyteller))]
[HarmonyPatch(nameof(Storyteller.AllIncidentTargets), MethodType.Getter)]
public class StorytellerTargetsPatch
{
    static void Postfix(List<IIncidentTarget> __result)
    {
        if (Multiplayer.Client == null) return;

        if (StorytellerTickPatch.updating && Factions.FactionElimination.IsEliminated(Faction.OfPlayer))
        {
            __result.Clear();
            return;
        }

        if (Multiplayer.MapContext != null)
        {
            __result.Clear();
            __result.Add(Multiplayer.MapContext);
        }
        else if (AsyncWorldTimeComp.tickingWorld)
        {
            __result.Clear();

            foreach (var caravan in Find.WorldObjects.Caravans)
                if (caravan.IsPlayerControlled)
                    __result.Add(caravan);

            __result.Add(Find.World);
        }
    }
}

[HarmonyPatch(typeof(QuestPart_ThreatsGenerator), nameof(QuestPart_ThreatsGenerator.MakeIntervalIncidents))]
internal static class QuestThreatsPatch
{
    static bool Prefix(QuestPart_ThreatsGenerator __instance, ref IEnumerable<FiringIncident> __result)
    {
        if (Multiplayer.Client == null || !StorytellerTickPatch.updating)
            return true;

        var map = __instance.mapParent?.Map;
        if (map == Multiplayer.MapContext && (!Multiplayer.GameComp.multifaction ||
            (__instance.quest.TryGetPlayerFaction(out var owner) ? owner : map?.ParentFaction) == Faction.OfPlayer &&
            !FactionElimination.IsEliminated(Faction.OfPlayer)))
            return true;

        __result = Enumerable.Empty<FiringIncident>();
        return false;
    }
}

[HarmonyPatch(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultParmsNow))]
static class MapContextIncidentParms
{
    static void Prefix(IIncidentTarget target, ref IncidentMapContext __state)
    {
        __state = IncidentMapContext.Enter(target);
    }

    static void Finalizer(IncidentMapContext __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute))]
static class MapContextIncidentExecute
{
    static bool Prefix(IncidentParms parms, ref IncidentMapContext __state)
    {
        __state = IncidentMapContext.Enter(parms.target);
        return Multiplayer.Client == null || !Factions.FactionElimination.IsEliminated(Faction.OfPlayer);
    }

    static void Finalizer(IncidentMapContext __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow))]
static class MapContextIncidentCanFire
{
    [HarmonyPriority(Priority.First)]
    static void Prefix(IncidentParms parms, ref IncidentMapContext __state) => __state = IncidentMapContext.Enter(parms.target);

    static void Finalizer(IncidentMapContext __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(Storyteller), nameof(Storyteller.TryFire))]
static class MapContextStorytellerTryFire
{
    static bool Prefix(FiringIncident fi, ref IncidentMapContext __state)
    {
        __state = IncidentMapContext.Enter(fi.parms.target);
        return Factions.IncidentPacing.Allow(fi);
    }

    // Include the native StoryState.Notify_IncidentFired after TryExecute, not
    // just the worker call. This also gives queued world->map incidents the map
    // clock and receiving faction throughout eligibility/execution/recording.
    static void Finalizer(IncidentMapContext __state) => __state?.Dispose();
}

[HarmonyPatch(typeof(Settlement), nameof(Settlement.IncidentTargetTags))]
static class SettlementIncidentTargetTagsPatch
{
    static IEnumerable<IncidentTargetTagDef> Postfix(IEnumerable<IncidentTargetTagDef> tags, Settlement __instance)
    {
        foreach (var tag in tags)
        {
            if (tag == IncidentTargetTagDefOf.Map_PlayerHome &&
                Factions.SharedMapHomeEligibility.SuppressForeignHome(__instance))
                continue;

            // Only return Map_Misc if player's faction is (heuristically) visiting the map
            // This affects multifaction where the storyteller ticks on every settlement for every faction separately
            if (tag != IncidentTargetTagDefOf.Map_Misc ||
                Find.AnyPlayerHomeMap != null && __instance.Map is { } m && m.mapPawns.AnyColonistSpawned)
                yield return tag;
        }
    }
}

[HarmonyPatch(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultThreatPointsNow))]
static class FixMultifactionPocketMapDefaultThreatPointsNow
{
    static bool Prefix(IIncidentTarget target, ref IncidentMapContext __state)
    {
        __state = IncidentMapContext.Enter(target);
        // StorytellerUtility.DefaultThreatPointsNow uses Find.AnyPlayerHomeMap if
        // the target map is a pocket map. In such a situation, we stop the method
        // from executing if Find.AnyPlayerHomeMap would return null, as otherwise
        // we'll end up with a very frequent error spam from spectator faction and
        // any other factions without a map.
        return Multiplayer.Client == null || target is not Map { IsPocketMap: true } || Find.AnyPlayerHomeMap != null;
    }

    static void Finalizer(IncidentMapContext __state) => __state?.Dispose();
}
