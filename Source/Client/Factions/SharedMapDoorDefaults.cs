using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class SharedMapDoorDefaults
{
    internal static void Initialize(IEnumerable<Thing> things, ISet<Thing> unforbidden)
    {
        foreach (var door in things.OfType<Building_Door>().Where(d => d.Faction == null).OrderBy(d => d.thingIDNumber))
            unforbidden.Add(door);
    }
}
