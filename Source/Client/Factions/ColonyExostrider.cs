using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class ColonyExostrider
{
    const int Clear = 6;
    const int BuildingDistance = 25;

    // The wreck leads to a colony's first mechlink, and the map is only generated with one.
    internal static void Place(Map map)
    {
        if (!ModsConfig.BiotechActive || SharedFinds.Active) return;
        var def = DefDatabase<GenStepDef>.GetNamedSilentFail("AncientExostriderRemains");
        if (def?.genStep is not GenStep_ScatterLayout step ||
            Find.Scenario.AllParts.Any(p => p is ScenPart_DisableMapGen && p.def.genStep == def)) return;

        // The step keeps this flag from whichever map this PC generated last.
        bool fallback = step.useFallback;
        try
        {
            step.useFallback = false;
            if (!TryFind(out var cell))
            {
                step.useFallback = true;
                if (!TryFind(out cell)) return;
            }
            step.ScatterAt(cell, map, default);
        }
        finally { step.useFallback = fallback; }

        bool TryFind(out IntVec3 cell) =>
            CellFinderLoose.TryFindRandomNotEdgeCellWith(5, c => step.CanScatterAt(c, map) && Unused(c, map), map, out cell);
    }

    internal static bool Available()
    {
        var core = DefDatabase<ThingDef>.GetNamedSilentFail("MechanoidTransponder");
        foreach (var map in Find.Maps)
        {
            if (!map.IsPlayerHome) continue;
            if (map.listerThings.AnyThingWithDef(ThingDefOf.AncientExostriderRemains) ||
                core != null && map.listerThings.AnyThingWithDef(core)) return true;
            if (core != null && Carried(map.mapPawns.AllPawnsSpawned, core, Faction.OfPlayer)) return true;
        }

        if (core != null)
            foreach (var caravan in Find.WorldObjects.Caravans)
                if (caravan.Faction == Faction.OfPlayer && Carried(caravan.PawnsListForReading, core, null)) return true;
        return false;
    }

    static bool Carried(IReadOnlyList<Pawn> pawns, ThingDef core, Faction faction)
    {
        for (int i = 0; i < pawns.Count; i++)
        {
            var pawn = pawns[i];
            if (faction != null && pawn.Faction != faction) continue;
            if (pawn.carryTracker?.CarriedThing?.def == core || pawn.inventory?.innerContainer.TotalStackCountOfDef(core) > 0)
                return true;
        }
        return false;
    }

    static bool Unused(IntVec3 center, Map map)
    {
        foreach (var building in map.listerBuildings.allBuildingsColonist)
            if (center.InHorDistOf(building.Position, BuildingDistance)) return false;

        foreach (var cell in CellRect.CenteredOn(center, Clear))
        {
            if (!cell.InBounds(map)) return false;
            foreach (var thing in cell.GetThingList(map))
                if (thing.def.category is ThingCategory.Item or ThingCategory.Pawn or ThingCategory.Building) return false;
            foreach (var colony in map.MpComp().factionData.Values)
                if (colony.zoneManager.ZoneAt(cell) != null || colony.areaManager.Home[cell]) return false;
        }
        return map.reachability.CanReachFactionBase(center, map.ParentFaction);
    }
}

[HarmonyPatch(typeof(StorytellerComp_MechanitorComplexQuest), nameof(StorytellerComp.MakeIntervalIncidents), MethodType.Enumerator)]
static class MechanitorOpportunity
{
    static bool Available(History history) =>
        ColonyQuestLimits.Scoped ? ColonyExostrider.Available() : history.mechanoidDatacoreOpportunityAvailable;

    static bool ReadOrLost(History history) => !ColonyQuestLimits.Scoped && history.mechanoidDatacoreReadOrLost;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var available = AccessTools.Field(typeof(History), nameof(History.mechanoidDatacoreOpportunityAvailable));
        var used = AccessTools.Field(typeof(History), nameof(History.mechanoidDatacoreReadOrLost));
        bool first = false, second = false;
        foreach (var instruction in instructions)
        {
            if (instruction.LoadsField(available))
            {
                first = true;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(MechanitorOpportunity), nameof(Available));
            }
            else if (instruction.LoadsField(used))
            {
                second = true;
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(MechanitorOpportunity), nameof(ReadOrLost));
            }
            yield return instruction;
        }
        if (!first || !second) throw new System.InvalidOperationException("Missing mechanitor quest datacore check");
    }
}
