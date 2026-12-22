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
    [ThreadStatic] private static SearchFrame current;
    [ThreadStatic] private static SearchFrame available;

    private static readonly Func<Building, Faction, bool, bool> buildingMatches = (building, faction, _) => building.Faction == faction;
    private static readonly Func<Pawn, Faction, bool, bool> pawnMatches = (pawn, faction, prisoners) =>
        prisoners && pawn.IsPrisoner ? pawn.HostFaction == faction : pawn.Faction == faction;

    internal static SearchScope EnterSearch(Map map)
    {
        if (SharedMapIncidentContext.ReceivingFaction(map) == null)
            return default;

        var frame = available;
        if (frame == null)
            frame = new SearchFrame();
        else
            available = frame.parent;
        frame.parent = current;
        frame.map = map;
        frame.active = true;
        frame.generation++;
        current = frame;
        return new SearchScope(frame);
    }

    internal readonly struct SearchScope : IDisposable
    {
        private readonly SearchFrame frame;
        private readonly ulong generation;

        internal SearchScope(SearchFrame frame)
        {
            this.frame = frame;
            generation = frame.generation;
        }

        public void Dispose()
        {
            if (frame == null || !frame.active || generation != frame.generation)
                return;
            if (current != frame)
                throw new InvalidOperationException("Destination searches must be disposed in reverse entry order.");

            frame.active = false;
            current = frame.parent;
            frame.buildings.Clear();
            frame.pawns.Clear();
            frame.map = null;
            frame.parent = available;
            available = frame;
        }
    }

    internal sealed class SearchFrame
    {
        internal Map map;
        internal SearchFrame parent;
        internal bool active;
        internal ulong generation;
        internal readonly Snapshots<Building> buildings = new();
        internal readonly Snapshots<Pawn> pawns = new();
    }

    internal sealed class Snapshots<T> where T : class
    {
        private sealed class Snapshot
        {
            internal List<T> native;
            internal Faction faction;
            internal bool prisoners;
            internal readonly List<T> result = new();
        }

        private readonly List<Snapshot> buffers = new();
        private int used;

        internal List<T> Get(List<T> native, Faction faction, bool prisoners, Func<T, Faction, bool, bool> matches)
        {
            // Native listers reuse mutable lists, and faction/host membership can
            // change without a list edit. Validate the projected sequence on
            // every read; never cache solely by list identity/count or game tick.
            for (int i = used - 1; i >= 0; i--)
            {
                var snapshot = buffers[i];
                if (snapshot.native != native || snapshot.faction != faction || snapshot.prisoners != prisoners)
                    continue;
                int selected = 0;
                bool same = true;
                for (int n = 0; n < native.Count; n++)
                    if (matches(native[n], faction, prisoners))
                    {
                        if (selected >= snapshot.result.Count || !ReferenceEquals(snapshot.result[selected], native[n]))
                        {
                            same = false;
                            break;
                        }
                        selected++;
                    }
                if (same && selected == snapshot.result.Count)
                    return snapshot.result;
            }

            // An earlier result may still be in use by native code. A mutation
            // gets a separate snapshot, never an in-place update of that result.
            if (used == buffers.Count)
                buffers.Add(new Snapshot());
            var next = buffers[used++];
            next.native = native;
            next.faction = faction;
            next.prisoners = prisoners;
            Fill(next.result, native, faction, prisoners, matches);
            return next.result;
        }

        internal void Clear()
        {
            for (int i = 0; i < used; i++)
            {
                buffers[i].native = null;
                buffers[i].faction = null;
                buffers[i].result.Clear();
            }
            used = 0;
        }
    }

    private static void Fill<T>(List<T> result, List<T> native, Faction faction, bool prisoners, Func<T, Faction, bool, bool> matches) where T : class
    {
        for (int i = 0; i < native.Count; i++)
            if (matches(native[i], faction, prisoners))
                result.Add(native[i]);
    }

    private static List<T> Filter<T>(List<T> native, Faction faction, bool prisoners, Snapshots<T> snapshots, Func<T, Faction, bool, bool> matches) where T : class
    {
        if (snapshots != null)
            return snapshots.Get(native, faction, prisoners, matches);

        // Adapters called outside an audited native search retain independent,
        // unpooled snapshots; callers may keep them for an arbitrary lifetime.
        var result = new List<T>();
        Fill(result, native, faction, prisoners, matches);
        return result;
    }

    internal static Faction ParentFaction(Faction native, Map map)
    {
        return SharedMapIncidentContext.ReceivingFaction(map) ?? native;
    }

    internal static List<Building> Buildings(List<Building> native, Map map)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        return receiver == null ? native : Filter(native, receiver, false, current?.map == map ? current.buildings : null, buildingMatches);
    }

    internal static List<Pawn> Colonists(List<Pawn> native, Map map)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        return receiver == null ? native : Filter(native, receiver, false, current?.map == map ? current.pawns : null, pawnMatches);
    }

    internal static List<Pawn> ColonistsAndPrisoners(List<Pawn> native, Map map)
    {
        var receiver = SharedMapIncidentContext.ReceivingFaction(map);
        // Prisoners belong to their host's colony, not their original faction's.
        return receiver == null ? native : Filter(native, receiver, true, current?.map == map ? current.pawns : null, pawnMatches);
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
        return receiver == null ? native : Filter(native, requested ?? receiver, false, current?.map == map ? current.buildings : null, buildingMatches);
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
    internal static void Prefix(Map map, out SharedMapIncidentTargets.SearchScope __state) =>
        __state = SharedMapIncidentTargets.EnterSearch(map);

    internal static void Finalizer(SharedMapIncidentTargets.SearchScope __state) => __state.Dispose();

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
    internal static void Prefix(Map ___map, out SharedMapIncidentTargets.SearchScope __state) =>
        __state = SharedMapIncidentTargets.EnterSearch(___map);

    internal static void Finalizer(SharedMapIncidentTargets.SearchScope __state) => __state.Dispose();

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
