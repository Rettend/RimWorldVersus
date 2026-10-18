using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// Only the collaborator's context API is substituted. Candidates and IL come
// from the installed game; the production helper/transpilers are linked as-is.
internal static class SharedMapIncidentContext
{
    internal static Map Map;
    internal static Faction Faction;

    internal static Faction ReceivingFaction(Map map)
    {
        return map != null && map == Map ? Faction : null;
    }
}
