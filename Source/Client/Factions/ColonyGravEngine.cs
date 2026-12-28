using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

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
        // A shared engine belongs to whoever claims it first, not to the colony that got the quest.
        if (engine.Faction != null || engine.questTags == null || SharedFinds.Active) return engine.Faction;
        var quests = Find.QuestManager.QuestsListForReading;
        foreach (var tag in engine.questTags)
            if (FactionQuestSignals.Owner(tag, quests) is { } owner) return owner;
        return null;
    }

    internal static bool Foreign(Thing thing) =>
        PlayerRelations.Active && thing.GetInnerIfMinified() is Building_GravEngine engine &&
        ColonyProperty.Protected(Owner(engine), TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer);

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
        var def = ThingDefOf.GravEngine;
        var spawned = map.listerThings.ThingsOfDef(def);
        if (GravshipFacilities.Active)
            foreach (var thing in spawned)
                if (thing is Building_GravEngine engine && Owner(engine) == faction) return engine;

        bool Mine(Thing thing) => thing.GetInnerIfMinified() is Building_GravEngine engine &&
            (Owner(engine) is not { } owner || owner == faction);
        var found = spawned.Find(Mine) ??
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

[HarmonyPatch]
static class ColonyBoarding
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(JobGiver_BoardOrLeaveGravship), nameof(JobGiver_BoardOrLeaveGravship.TryGiveJob));
        yield return AccessTools.Method(typeof(JobDriver_BoardOrLeaveGravship), nameof(JobDriver_BoardOrLeaveGravship.CheckFailedToBoardOrLeave));
    }

    static Building_GravEngine Assigned(List<Thing> engines, Pawn pawn)
    {
        if (!PlayerRelations.Active) return engines.FirstOrDefault() as Building_GravEngine;
        Building_GravEngine own = null, visitor = null;
        foreach (var thing in engines)
        {
            if (thing is not Building_GravEngine engine) continue;
            bool leave = engine.pawnsToLeave?.Contains(pawn) == true;
            if (!leave && engine.pawnsToBoard?.Contains(pawn) != true) continue;
            if (ColonyGravEngine.Owner(engine) == pawn.Faction)
            {
                if (own == null || engine.thingIDNumber < own.thingIDNumber) own = engine;
            }
            else if (leave && (visitor == null || engine.thingIDNumber < visitor.thingIDNumber)) visitor = engine;
        }
        return own ?? visitor;
    }

    static Job Bind(Job job, Building_GravEngine engine)
    {
        if (PlayerRelations.Active) job.targetB = engine;
        return job;
    }

    static Building_GravEngine ForDriver(Map map, JobDriver driver)
    {
        if (!PlayerRelations.Active) return GravshipUtility.GetPlayerGravEngine_NewTemp(map);
        if (map == null) return null;
        if (driver.job.targetB.Thing is Building_GravEngine engine) return engine.Map == map ? engine : null;
        return Assigned(map.listerThings.ThingsOfDef(ThingDefOf.GravEngine), driver.pawn);
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original, ILGenerator generator)
    {
        bool driver = original.DeclaringType == typeof(JobDriver_BoardOrLeaveGravship);
        var lookup = driver
            ? AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.GetPlayerGravEngine_NewTemp))
            : ((Func<IEnumerable<Thing>, Thing>)Enumerable.FirstOrDefault).Method;
        var selected = driver ? null : generator.DeclareLocal(typeof(Building_GravEngine));
        int bindings = 0;
        bool found = false;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(lookup))
            {
                found = true;
                yield return new CodeInstruction(driver ? OpCodes.Ldarg_0 : OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ColonyBoarding),
                    driver ? nameof(ForDriver) : nameof(Assigned)));
                if (!driver)
                {
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Stloc, selected);
                }
                continue;
            }

            yield return instruction;
            if (!driver && instruction.operand is MethodInfo { Name: nameof(JobMaker.MakeJob) } method && method.DeclaringType == typeof(JobMaker))
            {
                bindings++;
                yield return new CodeInstruction(OpCodes.Ldloc, selected);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ColonyBoarding), nameof(Bind)));
            }
        }
        if (!found || !driver && bindings != 2) throw new InvalidOperationException($"Missing gravship lookup in {original.Name}");
    }
}

[HarmonyPatch]
static class GravshipWarning
{
    static MethodBase TargetMethod() => MpMethodUtil.GetLambda(typeof(FormCaravanComp), nameof(FormCaravanComp.GetGizmos));

    static bool HasEngine(List<Thing> engines)
    {
        if (!ColonyGravEngine.Scoped) return engines.Count != 0;
        foreach (var thing in engines)
            if (thing is Building_GravEngine engine && ColonyGravEngine.Owner(engine) == Faction.OfPlayer) return true;
        return false;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var def = AccessTools.Field(typeof(ThingDefOf), nameof(ThingDefOf.GravEngine));
        var any = ((Func<List<Thing>, bool>)GenCollection.Any).Method;
        bool engines = false, found = false;
        foreach (var instruction in instructions)
        {
            if (instruction.LoadsField(def)) engines = true;
            if (engines && instruction.Calls(any))
            {
                instruction.operand = AccessTools.Method(typeof(GravshipWarning), nameof(HasEngine));
                engines = false;
                found = true;
            }
            yield return instruction;
        }
        if (!found) throw new InvalidOperationException("Missing caravan gravship warning");
    }
}
