using System;
using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class GravshipReady
{
    private static Func<ModSettings> options;
    private static FieldInfo enabled;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(GravshipReady));
        var settings = assembly.GetType("RimworldLetterGravShipReady.LGSSetting", true);
        enabled = settings.GetField("enable") ?? throw new MissingFieldException("enable");
        options = PawnSettings.Register("mpGravshipReady", settings, "RimworldLetterGravShipReady.LGSMod");
        plan.Add("RimworldLetterGravShipReady.Patch", "SpawnGravLetter", "static Void(Building_GravEngine)", nameof(Notify));
        return plan;
    }

    private static bool Notify(Building_GravEngine __0)
    {
        if (Multiplayer.Client == null) return true;
        if ((bool)enabled.GetValue(options()) && __0.Map is { } map && PlayerRelations.Player(__0.Faction))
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
