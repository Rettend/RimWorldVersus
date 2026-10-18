using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

var managed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "game-managed-dir.txt")).Trim();
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(managed, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
Assembly.GetExecutingAssembly().GetType(nameof(IncidentTargetChecks)).GetMethod(nameof(IncidentTargetChecks.Run))
    .Invoke(null, null);

// No game is initialized and no game methods are detoured. Check managed
// candidate adapters and transpiler output against the installed native IL.
internal static class IncidentTargetChecks
{
    private static int checks;

    public static void Run()
    {
        Candidates();
        NativeInstructions();
        Console.WriteLine($"Passed {checks} incident destination checks (managed fixtures/native IL; not a live game).");
    }

    private static void Candidates()
    {
        var owner = Uninitialized<Faction>();
        var receiver = Uninitialized<Faction>();
        var npc = Uninitialized<Faction>();
        var map = Uninitialized<Map>();
        var otherMap = Uninitialized<Map>();
        var receiverBuilding = Thing<Building>(receiver);
        var secondBuilding = Thing<Building>(receiver);
        List<Building> buildings = [Thing<Building>(owner), receiverBuilding, Thing<Building>(null), Thing<Building>(npc), secondBuilding];
        var receiverPawn = Thing<Pawn>(receiver);
        var ownerPawn = Thing<Pawn>(owner);
        var receiverPrisoner = Prisoner(npc, receiver);
        var ownerPrisoner = Prisoner(npc, owner);
        var capturedReceiver = Prisoner(receiver, owner);
        List<Pawn> colonists = [ownerPawn, receiverPawn, Thing<Pawn>(npc)];
        List<Pawn> colonyPawns = [ownerPawn, receiverPawn, receiverPrisoner, ownerPrisoner, capturedReceiver];

        Check(ReferenceEquals(SharedMapIncidentTargets.Buildings(buildings, map), buildings), "Unscoped building reads must be identical.");
        Check(ReferenceEquals(SharedMapIncidentTargets.Colonists(colonists, map), colonists), "Unscoped colonist reads must be identical.");
        Check(ReferenceEquals(SharedMapIncidentTargets.ColonistsAndPrisoners(colonyPawns, map), colonyPawns), "Unscoped prisoner reads must be identical.");
        Check(SharedMapIncidentTargets.ParentFaction(owner, map) == owner, "Unscoped ownership must stay native.");
        Check(SharedMapIncidentTargets.ParentFaction(null, map) == null, "The native null-parent boundary must stay null outside context.");
        Check(SharedMapIncidentTargets.ReachabilityFaction(owner, map, receiver) == owner, "Do not repair base reachability globally.");
        Check(ReferenceEquals(SharedMapIncidentTargets.ReachabilityBuildings(buildings, map, receiver), buildings), "Unscoped reachability lists must be identical.");

        SharedMapIncidentContext.Map = map;
        SharedMapIncidentContext.Faction = receiver;
        Check(SharedMapIncidentTargets.ParentFaction(owner, map) == receiver, "Drop centers must use their receiver, not settlement ownership.");
        Check(SharedMapIncidentTargets.ParentFaction(null, map) == receiver, "Explicit context supplies an otherwise missing parent faction.");
        Check(SharedMapIncidentTargets.ParentFaction(owner, otherMap) == owner, "Context must not leak to a different map.");
        Check(SharedMapIncidentTargets.ParentFaction(null, null) == null, "Null map boundaries do not invent a receiver.");
        var detachedRegion = Uninitialized<Region>();
        detachedRegion.mapIndex = -1;
        Check(SharedMapIncidentTargets.RegionFaction(owner, detachedRegion) == owner, "A detached native region with no map keeps its original faction.");
        Check(ReferenceEquals(SharedMapIncidentTargets.Buildings(buildings, otherMap), buildings), "Other maps retain their original candidates.");
        Check(SharedMapIncidentTargets.Buildings(buildings, map).SequenceEqual([receiverBuilding, secondBuilding]), "Building filters preserve native order and only receiving ownership.");
        Check(buildings.Count == 5, "Shared lister candidates must not be mutated.");
        Check(SharedMapIncidentTargets.Colonists(colonists, map).SequenceEqual([receiverPawn], ReferenceEqualityComparer.Instance), "Raid colonist destinations exclude other initial colonies.");
        Check(SharedMapIncidentTargets.ColonistsAndPrisoners(colonyPawns, map).SequenceEqual([receiverPawn, receiverPrisoner], ReferenceEqualityComparer.Instance), "Visitor prisoners follow host ownership, including captured player pawns.");
        Check(colonyPawns.Count == 5 && capturedReceiver.Faction == receiver, "Filtering must not alter pawns or prisoner state.");
        Check(SharedMapIncidentTargets.Buildings([buildings[0]], map).Count == 0, "An empty colony must reach native fallback, not another colony's building.");
        Check(SharedMapIncidentTargets.Colonists([ownerPawn], map).Count == 0, "An empty colony must reach native fallback, not another colony's pawn.");
        Check(SharedMapIncidentTargets.ColonistsAndPrisoners([ownerPrisoner, capturedReceiver], map).Count == 0, "A colony without local colonists/prisoners reaches the native visitor fallback.");
        Check(SharedMapIncidentTargets.ReachabilityFaction(owner, map, receiver) == receiver, "Scoped reachability honors its requested receiver.");
        Check(SharedMapIncidentTargets.ReachabilityFaction(owner, map, npc) == npc, "A caller explicitly querying another base keeps that meaning.");
        Check(SharedMapIncidentTargets.ReachabilityFaction(owner, map, null) == receiver, "A scoped null base query uses the receiver.");
        Check(SharedMapIncidentTargets.ReachabilityBuildings(buildings, map, owner).SequenceEqual([buildings[0]]), "Reachability building filters follow an explicit caller faction.");
        Check(SharedMapIncidentTargets.ReachabilityBuildings(buildings, map, null).SequenceEqual([receiverBuilding, secondBuilding]), "Null requested faction and selected reachability faction agree.");

        var snapshot = SharedMapIncidentTargets.Buildings(buildings, map);
        buildings.Clear();
        SharedMapIncidentContext.Faction = owner;
        Check(snapshot.SequenceEqual([receiverBuilding, secondBuilding]), "Reusable native lister lists and context changes cannot alter a filtered result later.");
        SharedMapIncidentContext.Faction = null;
        Check(ReferenceEquals(SharedMapIncidentTargets.Buildings(buildings, map), buildings), "Ending context restores exact native reads.");
    }

    private static void NativeInstructions()
    {
        var destinations = SharedMapIncidentTargetCandidatesPatch.TargetMethods().ToList();
        Check(destinations.Count == 4 && destinations.All(m => m != null), "All four audited native destination signatures must resolve.");
        foreach (var method in destinations)
        {
            var original = PatchProcessor.GetOriginalInstructions(method);
            var patched = SharedMapIncidentTargetCandidatesPatch.Transpiler(original, method).ToList();
            OriginalPreserved(original, patched, method);
            var calls = AdapterCalls(patched);
            var expected = method.Name switch
            {
                nameof(RCellFinder.TryFindRandomSpotJustOutsideColony) => new[] { "Buildings", "Buildings", "ColonistsAndPrisoners" },
                nameof(DropCellFinder.TryFindRaidDropCenterClose) => ["ParentFaction", "Buildings"],
                nameof(DropCellFinder.FindRaidDropCenterDistant) => ["ParentFaction", "Buildings"],
                _ => ["Buildings", "Buildings", "Colonists"]
            };
            Check(calls.Select(c => ((MethodInfo)c.operand).Name).SequenceEqual(expected), $"Exact audited source matches: {method}.");
            int mapArgument = method.Name == nameof(DropCellFinder.FindRaidDropCenterDistant) ? 0 : 1;
            foreach (var call in calls)
                Check(patched[patched.IndexOf(call) - 1].IsLdarg(mapArgument), $"Correct map argument for {method.Name}.");
            Console.WriteLine($"{method}: {string.Join(", ", expected)}");
        }

        foreach (var method in SharedMapIncidentTargetReachabilityPatch.TargetMethods())
        {
            var original = PatchProcessor.GetOriginalInstructions(method);
            var patched = SharedMapIncidentTargetReachabilityPatch.Transpiler(original, method).ToList();
            OriginalPreserved(original, patched, method);
            var calls = AdapterCalls(patched);
            var expected = method.Name == nameof(Reachability.CanReachColony)
                ? new[] { "ParentFaction" } : ["ReachabilityFaction", "ReachabilityBuildings"];
            Check(calls.Select(c => ((MethodInfo)c.operand).Name).SequenceEqual(expected), $"Exact scoped reachability matches: {method}.");
            if (method.Name == nameof(Reachability.CanReachFactionBase))
            {
                foreach (var call in calls)
                    Check(patched[patched.IndexOf(call) - 1].IsLdarg(2), "Explicit base-faction argument is supplied to reachability adapters.");
                Check(patched.Any(i => i.Calls(AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReachBiggestMapEdgeDistrict)))), "Native empty-colony reachability fallback is retained.");
            }
            Console.WriteLine($"{method}: {string.Join(", ", expected)}");
        }

        var sightMethods = SharedMapIncidentTargetVisitorSightPatch.TargetMethods().ToList();
        Check(sightMethods.Count == 1, "Exactly one native visitor LOS region processor must match.");
        foreach (var method in sightMethods)
        {
            var original = PatchProcessor.GetOriginalInstructions(method);
            var patched = SharedMapIncidentTargetVisitorSightPatch.Transpiler(original).ToList();
            OriginalPreserved(original, patched, method);
            var calls = AdapterCalls(patched);
            Check(calls.Count == 1 && ((MethodInfo)calls[0].operand).Name == "RegionFaction", "Visitor LOS must count only receiving-colony buildings.");
            Check(patched[patched.IndexOf(calls[0]) - 1].IsLdarg(1), "Visitor LOS receiver lookup uses its Region's map.");
            Console.WriteLine($"{method.DeclaringType.FullName}.{method.Name}: RegionFaction");
        }
    }

    private static void OriginalPreserved(List<CodeInstruction> original, List<CodeInstruction> patched, MethodBase method)
    {
        Check(patched.Where(original.Contains).SequenceEqual(original), $"Original instructions, labels, branches and fallbacks must remain ordered: {method}.");
        Check(patched.Except(original).All(i => i.opcode == OpCodes.Call || i.opcode == OpCodes.Ldfld || i.IsLdarg()), $"Only context/list adapters may be added: {method}.");
    }

    private static List<CodeInstruction> AdapterCalls(List<CodeInstruction> instructions)
    {
        return instructions.Where(i => i.operand is MethodInfo method && method.DeclaringType == typeof(SharedMapIncidentTargets)).ToList();
    }

    private static T Uninitialized<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static T Thing<T>(Faction faction) where T : Verse.Thing
    {
        var thing = Uninitialized<T>();
        AccessTools.Field(typeof(Verse.Thing), "factionInt").SetValue(thing, faction);
        return thing;
    }

    private static Pawn Prisoner(Faction original, Faction host)
    {
        var pawn = Thing<Pawn>(original);
        pawn.guest = Uninitialized<Pawn_GuestTracker>();
        pawn.guest.guestStatusInt = GuestStatus.Prisoner;
        AccessTools.Field(typeof(Pawn_GuestTracker), "hostFactionInt").SetValue(pawn.guest, host);
        return pawn;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        checks++;
    }
}
