using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

public static class FactionExtensions
{
    // Sets the current Faction.OfPlayer
    // Applies faction's world components
    // Applies faction's map components if map not null
    public static void PushFaction(this Map map, Faction f, bool force = false)
    {
        var faction = FactionContext.Push(f, force);
        if (faction == null) return;

        Multiplayer.WorldComp?.SetFaction(faction);
        map?.MpComp().SetFaction(faction);
    }

    public static void PushFaction(this Map map, int factionId)
    {
        Faction faction = Find.FactionManager.GetById(factionId);
        map.PushFaction(faction);
    }

    public static Faction PopFaction() => PopFaction(null);

    public static Faction PopFaction(this Map map)
    {
        Faction faction = FactionContext.Pop();
        if (faction == null) return null;

        Multiplayer.WorldComp?.SetFaction(faction);
        map?.MpComp().SetFaction(faction);

        return faction;
    }

    private sealed class QuestOwner
    {
        internal int id;
    }

    private static readonly ConditionalWeakTable<Quest, QuestOwner> owners = new();

    internal static void RecordOwner(this Quest quest, Faction faction)
    {
        if (faction?.IsPlayer == true)
            owners.GetValue(quest, static _ => new QuestOwner()).id = faction.loadID;
    }

    internal static void ExposeOwner(this Quest quest)
    {
        if (Scribe.mode == LoadSaveMode.Saving && owners.TryGetValue(quest, out var owner))
            Scribe_Values.Look(ref owner.id, "mpQuestFaction", -1);
        else if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            int id = -1;
            Scribe_Values.Look(ref id, "mpQuestFaction", -1);
            if (id >= 0)
                owners.GetValue(quest, static _ => new QuestOwner()).id = id;
        }
    }

    public static bool TryGetPlayerFaction(this Quest quest, out Faction faction)
    {
        if (owners.TryGetValue(quest, out var owner) && Find.FactionManager.GetById(owner.id) is { IsPlayer: true } recorded)
        {
            faction = recorded;
            return true;
        }

        faction = quest.QuestLookTargets
            .Where(t => t.HasWorldObject && t.WorldObject is Settlement)
            .Select(t => ((Settlement)t.WorldObject).Faction)
            .FirstOrDefault(f => f?.IsPlayer == true);

        return faction != null;
    }
}
