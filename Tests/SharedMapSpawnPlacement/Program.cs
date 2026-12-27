using System.Reflection;
using System.Runtime.Loader;
using Multiplayer.Client.Factions;
using Verse;

var managed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "game-managed-dir.txt")).Trim();
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(managed, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
// Install the read-only resolver before loading the game's managed geometry/RNG.
Assembly.GetExecutingAssembly().GetType(nameof(SpawnPlacementChecks)).GetMethod(nameof(SpawnPlacementChecks.Run))
    .Invoke(null, null);

static class SpawnPlacementChecks
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }

        var size = Cell(250, 250);
        var centralHost = new[] { Cell(125, 125) };
        var originalHost = centralHost.ToArray();
        var centralChoices = new HashSet<IntVec3>();
        for (int seed = 0; seed < 128; seed++)
        {
            var center = Find(seed, size, centralHost);
            Check(InBand(center, centralHost), "A central native host needs a separate 60–90-tile start, not its mirrored center.");
            Check(Inland(center, size, 40), "A 250-tile map needs at least 40 tiles from the candidate center to each edge.");
            centralChoices.Add(center);
        }
        Check(centralChoices.Count > 8, "Different synchronized RNG seeds should distribute arrivals, not always choose a scan-order corner.");
        Check(centralChoices.Any(c => c.x < 125 && c.z < 125) && centralChoices.Any(c => c.x > 125 && c.z > 125),
            "Valid sites on opposite diagonals should both be eligible.");
        Check(centralHost.SequenceEqual(originalHost), "Searching must not move the native host's start.");

        var offCenterHost = new[] { Cell(70, 160) };
        for (int seed = 0; seed < 32; seed++)
        {
            var center = Find(seed, size, offCenterHost);
            Check(InBand(center, offCenterHost) && Inland(center, size, 40), "An off-center host must retain the same moderate-distance, inland policy.");
        }

        // Pawns, player buildings and saved faction starts all enter the same
        // obstacle list in TryFindArrival, regardless of which faction owns them.
        var existing = new[] { Cell(125, 125), Cell(65, 65), Cell(185, 185), Cell(150, 80), Cell(85, 165) };
        var saved = existing.ToArray();
        for (int seed = 0; seed < 32; seed++)
        {
            var center = Find(seed, size, existing);
            Check(existing.All(p => DistanceSquared(center, p) >= 45 * 45), "Every existing start/pawn/building must retain the 45-tile minimum separation.");
            Check(InBand(center, existing), "Distance preference must be measured from the nearest existing colony, not the original host alone.");
        }
        Check(existing.SequenceEqual(saved), "Additional-faction searches must not mutate saved start positions.");

        var reference = Cell(130, 130);
        var belowBand = Cell(76, 130); // 54 tiles: six below the band.
        var aboveBand = Cell(202, 196); // About 98 tiles: eight above it.
        var farCorner = Cell(40, 40);
        var tooClose = Cell(88, 130); // 42 tiles: forbidden even if otherwise safe.
        var fallbackSites = new HashSet<IntVec3> { belowBand, aboveBand, farCorner, tooClose };
        Check(Find(11, size, new[] { reference }, fallbackSites.Contains) == belowBand,
            "When band sites are blocked, choose the safe site closest to the band, not the farthest corner.");
        fallbackSites.Remove(belowBand);
        Check(Find(11, size, new[] { reference }, fallbackSites.Contains) == aboveBand,
            "An above-band fallback should still be the closest safe option, never a maximum-distance start.");
        fallbackSites.Add(Cell(70, 130)); // Exactly 60: now the preferred band is viable.
        Check(Find(11, size, new[] { reference }, fallbackSites.Contains) == Cell(70, 130),
            "A safe band site must outrank every fallback.");
        Check(Find(12, size, new[] { reference }, c => c == Cell(40, 130)) == Cell(40, 130),
            "The preferred band includes its 90-tile boundary.");

        foreach (int length in new[] { 100, 175, 200, 225, 300, 325 })
        {
            var smallSize = Cell(length, length);
            var host = new[] { Cell(length / 2, length / 2) };
            var center = Find(17, smallSize, host);
            int margin = Math.Max(9, length * 40 / 250);
            Check(Inland(center, smallSize, margin), "Edge room must scale with normal map sizes without disappearing on smaller maps.");
            Check(DistanceSquared(center, host[0]) >= 45 * 45, "Scaling edge room must never relax colony separation.");
        }
        var rectangular = Cell(250, 175);
        Check(Inland(Find(18, rectangular, new[] { Cell(125, 87) }), rectangular, 28),
            "Rectangular maps should scale the shared margin to their shorter side.");

        Rand.PushState(817);
        try
        {
            ulong before = RandState;
            Check(!SharedMapSpawnPlacement.TryFind(size, centralHost, _ => false, out var blocked) && !blocked.IsValid,
                "A blocked or unreachable map must reject arrival, not bypass validation for a fallback.");
            Check(RandState == before, "A failed search must not advance synchronized RNG.");
            Check(!SharedMapSpawnPlacement.TryFind(size, new[] { reference }, c => c == tooClose, out _),
                "No overlap fallback is permitted when the only safe site is within 45 tiles.");
            Check(!SharedMapSpawnPlacement.TryFind(size, centralHost, c => c.x < 40 || c.z < 40 || c.x >= 210 || c.z >= 210, out _),
                "No edge fallback is permitted when all inland sites are blocked.");
            Check(!SharedMapSpawnPlacement.TryFind(Cell(75, 75), new[] { Cell(37, 37) }, _ => true, out _),
                "A map too small to fit the minimum separation should fail cleanly.");
            Check(!SharedMapSpawnPlacement.TryFind(size, Array.Empty<IntVec3>(), _ => true, out _),
                "An existing-map arrival without existing colony positions must fail cleanly.");
            Check(RandState == before, "All rejected searches must preserve synchronized RNG.");
        }
        finally { Rand.PopState(); }

        var first = Seeded(4242, size, existing);
        var second = Seeded(4242, size, existing.Reverse().ToArray());
        Check(first == second, "Identical synchronized RNG seeds and obstacles must produce the same cell and RNG state regardless of obstacle ordering.");
        Check(Seeded(4242, size, existing) == first, "Repeating a command from the same native RNG state must reproduce its arrival exactly.");

        Console.WriteLine($"Passed {checks} shared-map spawn-placement checks using native Verse geometry and RNG.");
    }

    static IntVec3 Cell(int x, int z) => new(x, 0, z);
    static ulong RandState => (ulong)typeof(Rand).GetProperty("StateCompressed", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
    static int DistanceSquared(IntVec3 a, IntVec3 b) => (a - b).LengthHorizontalSquared;
    static bool InBand(IntVec3 center, IReadOnlyList<IntVec3> obstacles)
    {
        int nearest = obstacles.Min(p => DistanceSquared(center, p));
        return nearest >= 60 * 60 && nearest <= 90 * 90;
    }
    static bool Inland(IntVec3 center, IntVec3 size, int margin) =>
        center.x >= margin && center.z >= margin && center.x < size.x - margin && center.z < size.z - margin;

    static IntVec3 Find(int seed, IntVec3 size, IReadOnlyList<IntVec3> obstacles, Predicate<IntVec3> valid = null) =>
        Seeded(seed, size, obstacles, valid).center;

    static (IntVec3 center, ulong state) Seeded(int seed, IntVec3 size, IReadOnlyList<IntVec3> obstacles, Predicate<IntVec3> valid = null)
    {
        Rand.PushState(seed);
        try
        {
            if (!SharedMapSpawnPlacement.TryFind(size, obstacles, valid ?? (_ => true), out var center))
                throw new Exception("Expected a valid arrival area.");
            return (center, RandState);
        }
        finally { Rand.PopState(); }
    }
}
