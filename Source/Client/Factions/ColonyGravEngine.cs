using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class ColonyGravEngine
{
    sealed class Cache
    {
        internal int tick = -1;
        internal readonly Dictionary<(Map, Faction), Building_GravEngine> engines = [];
    }

    // Local UI reads must never decide what the simulation sees later in the same tick.
    static readonly Cache simulation = new();
    static readonly Cache local = new();

    internal static void Clear()
    {
        simulation.engines.Clear();
        local.engines.Clear();
    }

    internal static bool Scoped => PlayerRelations.Active && PlayerRelations.Player(Faction.OfPlayerSilentFail);

    internal static Faction Owner(Building_GravEngine engine)
    {
        if (engine.Faction != null || engine.questTags == null) return engine.Faction;
        var quests = Find.QuestManager.QuestsListForReading;
        foreach (var tag in engine.questTags)
            if (FactionQuestSignals.Owner(tag, quests) is { } owner) return owner;
        return null;
    }

    internal static bool Foreign(Building_GravEngine engine) =>
        PlayerRelations.Active && ColonyProperty.Protected(Owner(engine), Faction.OfPlayer);

    internal static Building_GravEngine Get(Map map)
    {
        var faction = Faction.OfPlayer;
        var cache = Multiplayer.InInterface ? local : simulation;
        if (cache.tick != Find.TickManager.TicksGame)
        {
            cache.engines.Clear();
            cache.tick = Find.TickManager.TicksGame;
        }
        if (cache.engines.TryGetValue((map, faction), out var engine)) return engine;
        return cache.engines[(map, faction)] = Search(map, faction);
    }

    static Building_GravEngine Search(Map map, Faction faction)
    {
        bool Mine(Thing thing) => thing.GetInnerIfMinified() is Building_GravEngine engine &&
            (Owner(engine) is not { } owner || owner == faction);

        var def = ThingDefOf.GravEngine;
        var found = map.listerThings.ThingsOfDef(def).Find(Mine) ??
                    map.listerThings.ThingsOfDef(def.minifiedDef).Find(Mine);
        if (found == null)
        {
            var held = new List<Thing>();
            ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForDef(def.minifiedDef), held,
                allowUnreal: true, null, alsoGetSpawnedThings: false);
            found = held.Find(Mine);
        }
        return found?.GetInnerIfMinified() as Building_GravEngine;
    }
}

[HarmonyPatch(typeof(StorytellerComp_ImportantQuest), nameof(StorytellerComp_ImportantQuest.BeenGivenQuest), MethodType.Getter)]
static class ImportantQuestPerColony
{
    static bool Prefix(StorytellerComp_ImportantQuest __instance, ref bool __result)
    {
        if (!ColonyGravEngine.Scoped) return true;
        var def = __instance.Props.questDef;
        __result = Find.QuestManager.QuestsListForReading.Any(quest => quest.root == def &&
            (!quest.TryGetPlayerFaction(out var owner) || owner == Faction.OfPlayer));
        return false;
    }
}

[HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.GetPlayerGravEngine_NewTemp))]
static class FindOwnGravEngine
{
    static bool Prefix(Map map, ref Building_GravEngine __result)
    {
        if (!ModsConfig.OdysseyActive || map == null || !ColonyGravEngine.Scoped) return true;
        __result = ColonyGravEngine.Get(map);
        return false;
    }
}

[HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.PlayerHasGravEngine), [])]
static class HasOwnGravEngine
{
    static bool Prefix(ref bool __result)
    {
        if (!ModsConfig.OdysseyActive || !ColonyGravEngine.Scoped) return true;
        var faction = Faction.OfPlayer;
        __result = Find.CurrentGravship?.Faction == faction ||
            Find.Maps.Exists(GravshipUtility.PlayerHasGravEngine) ||
            Find.WorldObjects.AllWorldObjects.Exists(o => o.Faction == faction && o is not RimWorld.Planet.MapParent &&
                o is IThingHolder holder && ThingOwnerUtility.GetAllThingsRecursively(holder)
                    .Exists(t => t.GetInnerIfMinified().def == ThingDefOf.GravEngine));
        return false;
    }
}

[HarmonyPatch(typeof(Building_GravEngine), nameof(Building_GravEngine.Inspect))]
static class InspectOwnGravEngine
{
    static bool Prefix(Building_GravEngine __instance) => !ColonyGravEngine.Foreign(__instance);
}

[HarmonyPatch(typeof(Building_GravEngine), nameof(Building_GravEngine.GetFloatMenuOptions))]
static class ForeignGravEngineMenu
{
    static void Postfix(Building_GravEngine __instance, ref IEnumerable<FloatMenuOption> __result)
    {
        if (ColonyGravEngine.Foreign(__instance)) __result = [];
    }
}

[HarmonyPatch(typeof(Building_GravEngine), nameof(Building_GravEngine.GetGizmos))]
static class ForeignGravEngineGizmos
{
    static void Postfix(Building_GravEngine __instance, ref IEnumerable<Gizmo> __result)
    {
        if (!Find.ResearchManager.gravEngineInspected && ColonyGravEngine.Foreign(__instance)) __result = [];
    }
}
