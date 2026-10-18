using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class SharedMapSpawnPlacement
{
    const int Separation = 45;
    const int PreferredMinimum = 60;
    const int PreferredMaximum = 90;
    const int GridStep = 6;

    internal static bool TryFind(IntVec3 size, IReadOnlyList<IntVec3> obstacles, Predicate<IntVec3> valid, out IntVec3 center)
    {
        center = IntVec3.Invalid;
        if (obstacles.Count == 0)
            return false;

        // Forty tiles of building room on a standard 250 map, scaled down for
        // smaller maps. Never relax the margin or separation to force a start.
        int margin = Math.Max(9, Math.Min(size.x, size.z) * 40 / 250);
        var candidates = new List<(IntVec3 cell, double bandDistance)>();
        for (int z = margin; z < size.z - margin; z += GridStep)
        for (int x = margin; x < size.x - margin; x += GridStep)
        {
            var candidate = new IntVec3(x, 0, z);
            int distanceSquared = obstacles.Min(p => (p - candidate).LengthHorizontalSquared);
            if (distanceSquared < Separation * Separation)
                continue;

            double distance = Math.Sqrt(distanceSquared);
            double bandDistance = Math.Max(PreferredMinimum - distance, Math.Max(0, distance - PreferredMaximum));
            candidates.Add((candidate, bandDistance));
        }

        var choices = new List<IntVec3>();
        double best = double.PositiveInfinity;
        foreach (var candidate in candidates.OrderBy(c => c.bandDistance))
        {
            if (candidate.bandDistance > best)
                break;
            if (!valid(candidate.cell))
                continue;
            choices.Add(candidate.cell);
            best = candidate.bandDistance;
        }
        if (choices.Count == 0)
            return false;

        // Called only by the synchronized map command, within its native map
        // RNG context. A failed search consumes no randomness; a successful one
        // samples safe sites in the band, or the closest safe fallback to it.
        center = choices[Rand.Range(0, choices.Count)];
        return true;
    }
}
