using System;
using System.Collections.Generic;

namespace Multiplayer.Client.Factions;

static class KitRules
{
    internal static int BaseLevel(int rolled, int aptitude, int floor) =>
        Math.Min(20, Math.Max(rolled, floor - aptitude));

    internal static bool SameGenes<T>(IEnumerable<T> actual, IEnumerable<T> required)
    {
        var missing = new HashSet<T>(required);
        foreach (var gene in actual)
            if (!missing.Remove(gene)) return false;
        return missing.Count == 0;
    }
}
