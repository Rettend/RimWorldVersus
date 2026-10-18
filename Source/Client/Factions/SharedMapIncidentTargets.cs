using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

internal static class SharedMapIncidentTargets
{
    internal static Faction ParentFaction(Faction native, Map map)
    {
        return SharedMapIncidentContext.ReceivingFaction(map) ?? native;
    }

    internal static List<Building> Buildings(List<Building> native, Map map)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        return receiver == null ? native : native.Where(b => b.Faction == receiver).ToList();
    }

    internal static List<Pawn> Colonists(List<Pawn> native, Map map)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        return receiver == null ? native : native.Where(p => p.Faction == receiver).ToList();
    }

    internal static List<Pawn> ColonistsAndPrisoners(List<Pawn> native, Map map)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        // Prisoners belong to their host's colony, not their original faction's.
        return receiver == null ? native : native.Where(p =>
            p.IsPrisoner ? p.HostFaction == receiver : p.Faction == receiver).ToList();
    }

    internal static Faction ReachabilityFaction(Faction native, Map map, Faction requested)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        // Native 1.6 ignores factionBaseFaction. Honor explicit callers in this
        // scope, rather than changing every base query to the incident receiver.
        return receiver == null ? native : requested ?? receiver;
    }

    internal static List<Building> ReachabilityBuildings(List<Building> native, Map map, Faction requested)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        return receiver == null ? native : native.Where(b => b.Faction == (requested ?? receiver)).ToList();
    }

    internal static Faction RegionFaction(Faction native, Region region)
    {
        return SharedMapIncidentContext.ReceivingFaction(region.Map) ?? native;
    }

    internal static IEnumerable<CodeInstruction> AdaptCandidates(IEnumerable<CodeInstruction> instructions, int mapArgument)
    {
        var buildings = AccessTools.Field(typeof(ListerBuildings), nameof(ListerBuildings.allBuildingsColonist));
        var beds = AccessTools.Method(typeof(ListerBuildings), nameof(ListerBuildings.AllBuildingsColonistOfDef));
        var colonists = AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.FreeColonistsSpawned));
        var colonyPawns = AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.FreeColonistsAndPrisonersSpawned));
        var parentFaction = AccessTools.PropertyGetter(typeof(Map), nameof(Map.ParentFaction));

        foreach (var instruction in instructions)
        {
            yield return instruction;

            string adapter = null;
            if (instruction.LoadsField(buildings) || instruction.Calls(beds))
                adapter = nameof(Buildings);
            else if (instruction.Calls(colonists))
                adapter = nameof(Colonists);
            else if (instruction.Calls(colonyPawns))
                adapter = nameof(ColonistsAndPrisoners);
            else if (instruction.Calls(parentFaction))
                adapter = nameof(ParentFaction);

            if (adapter == null)
                continue;

            // Eager private lists avoid retaining a lazy query over the lister's
            // reusable result lists. Source order and all native RNG stay intact.
            yield return CodeInstruction.LoadArgument(mapArgument);
            yield return CodeInstruction.Call(typeof(SharedMapIncidentTargets), adapter);
        }
    }
}

// Adapt only these native destination helpers. In particular, combat target
// selection, hostility, raid strategies and the map's real owner are untouched.
[HarmonyPatch]
internal static class SharedMapIncidentTargetCandidatesPatch
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(RCellFinder), nameof(RCellFinder.TryFindRandomSpotJustOutsideColony),
            [typeof(IntVec3), typeof(Map), typeof(Pawn), typeof(IntVec3).MakeByRefType(), typeof(Predicate<IntVec3>)]);
        yield return AccessTools.Method(typeof(DropCellFinder), nameof(DropCellFinder.TryFindRaidDropCenterClose));
        yield return AccessTools.Method(typeof(DropCellFinder), nameof(DropCellFinder.FindRaidDropCenterDistant));
        yield return AccessTools.Method(typeof(GenAI), nameof(GenAI.RandomRaidDest));
    }

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        int mapArgument = __originalMethod.Name == nameof(DropCellFinder.FindRaidDropCenterDistant) ? 0 : 1;
        return SharedMapIncidentTargets.AdaptCandidates(instructions, mapArgument);
    }
}

[HarmonyPatch]
internal static class SharedMapIncidentTargetReachabilityPatch
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReachColony));
        yield return AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReachFactionBase));
    }

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var map = AccessTools.Field(typeof(Reachability), "map");
        var parentFaction = AccessTools.PropertyGetter(typeof(Map), nameof(Map.ParentFaction));
        var playerFaction = AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer));
        var buildings = AccessTools.Field(typeof(ListerBuildings), nameof(ListerBuildings.allBuildingsColonist));
        bool colony = __originalMethod.Name == nameof(Reachability.CanReachColony);

        foreach (var instruction in instructions)
        {
            yield return instruction;

            if (colony ? instruction.Calls(playerFaction) : instruction.Calls(parentFaction) || instruction.LoadsField(buildings))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, map);
                if (!colony)
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                yield return CodeInstruction.Call(typeof(SharedMapIncidentTargets), colony
                    ? nameof(SharedMapIncidentTargets.ParentFaction)
                    : instruction.Calls(parentFaction)
                        ? nameof(SharedMapIncidentTargets.ReachabilityFaction)
                        : nameof(SharedMapIncidentTargets.ReachabilityBuildings));
            }
        }
    }
}

[HarmonyPatch]
internal static class SharedMapIncidentTargetVisitorSightPatch
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        // The LOS region processor is a compiler-generated closure. Match its
        // helper name and Region signature, not its compiler-generated number.
        return typeof(RCellFinder).GetNestedTypes(AccessTools.all)
            .SelectMany(AccessTools.GetDeclaredMethods)
            .Where(method => method.Name.StartsWith("<TryFindRandomSpotJustOutsideColony>") &&
                method.ReturnType == typeof(bool) && method.GetParameters().Length == 1 &&
                method.GetParameters()[0].ParameterType == typeof(Region));
    }

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var playerFaction = AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.Calls(playerFaction))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return CodeInstruction.Call(typeof(SharedMapIncidentTargets), nameof(SharedMapIncidentTargets.RegionFaction));
            }
        }
    }
}
