using System;
using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class GravshipReady
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(GravshipReady));
        plan.Add("RimworldLetterGravShipReady.Patch", "SpawnGravLetter", "static Void(Building_GravEngine)", nameof(Notify));
        return plan;
    }

    private static bool Notify(Building_GravEngine __0)
    {
        if (Multiplayer.Client == null) return true;
        if (__0.Map is { } map && PlayerRelations.Player(__0.Faction))
        {
            map.PushFaction(__0.Faction, force: true);
            try
            {
                Find.LetterStack.ReceiveLetter("LGS_Letter_Label".Translate(), "LGS_Letter_Text".Translate(),
                    LetterDefOf.NeutralEvent, __0);
            }
            finally { map.PopFaction(); }
        }
        return false;
    }
}
