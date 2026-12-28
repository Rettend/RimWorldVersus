using System.Collections.Generic;
using Verse;

namespace Multiplayer.Client;

public class CustomFactionMapData : IExposable
{
    public Map map;
    public int factionId;

    public HashSet<Thing> claimed = new();
    public HashSet<Thing> unforbidden = new();
    private HashSet<Thing> borrowed = new();

    internal bool CanShare(Thing item) => unforbidden.Contains(item) && !borrowed.Contains(item);

    internal bool SetAllowed(Thing item, bool allowed, bool fromAlly = false)
    {
        if (!allowed || !fromAlly) borrowed.Remove(item);
        if (!allowed) return unforbidden.Remove(item);
        if (!unforbidden.Add(item)) return false;
        if (fromAlly) borrowed.Add(item);
        return true;
    }

    internal bool Toggle(Thing item, bool allowed, bool borrower)
    {
        bool changed = SetAllowed(item, allowed, borrower);
        if (borrower && allowed) borrowed.Add(item);
        return changed;
    }

    internal bool Separate(Thing item, int owner, bool lostOwner, bool stillShared)
    {
        if (owner == factionId) return SetAllowed(item, true);
        if (lostOwner) return SetAllowed(item, false);
        if (stillShared) return SetAllowed(item, true, true);
        return borrowed.Contains(item) && SetAllowed(item, false);
    }

    // Loading ctor
    public CustomFactionMapData(Map map)
    {
        this.map = map;
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref factionId, "factionId");
        Scribe_Collections.Look(ref unforbidden, "unforbidden", LookMode.Reference);
        Scribe_Collections.Look(ref borrowed, "borrowedItems", LookMode.Reference);
        borrowed ??= new();
    }

    public static CustomFactionMapData New(int factionId, Map map)
    {
        return new CustomFactionMapData(map) { factionId = factionId };
    }
}
