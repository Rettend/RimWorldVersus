using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

public sealed class RelationOffers : IExposable
{
    public sealed class Offer : IExposable
    {
        public int from, to;
        public FactionRelationKind kind;

        public void ExposeData()
        {
            Scribe_Values.Look(ref from, "from");
            Scribe_Values.Look(ref to, "to");
            Scribe_Values.Look(ref kind, "kind");
        }
    }

    List<Offer> offers = new();

    public void ExposeData()
    {
        Scribe_Collections.Look(ref offers, "offers", LookMode.Deep);
        offers ??= new();
    }

    internal static IEnumerable<(Faction, Faction)> PlayerPairs(IEnumerable<Faction> factions, Faction spectator)
    {
        if (spectator == null) yield break;
        foreach (var a in factions)
        {
            if (!a.IsPlayer || a.temporary || a == spectator) continue;
            foreach (var b in factions)
                if (b.IsPlayer && !b.temporary && b != spectator && a.loadID < b.loadID)
                    yield return (a, b);
        }
    }

    internal static void Normalize(IEnumerable<Faction> factions, Faction spectator)
    {
        foreach (var (a, b) in PlayerPairs(factions, spectator))
        {
            var ab = a.RelationWith(b, allowNull: true);
            var ba = b.RelationWith(a, allowNull: true);
            var kind = ab?.kind == FactionRelationKind.Hostile || ba?.kind == FactionRelationKind.Hostile
                ? FactionRelationKind.Hostile
                : ab?.kind == FactionRelationKind.Ally || ba?.kind == FactionRelationKind.Ally
                    ? FactionRelationKind.Ally : FactionRelationKind.Neutral;
            if (ab == null || ba == null)
                a.SetRelation(new FactionRelation(b, kind));
            Set(a, b, kind);
        }
    }

    internal static void Set(Faction a, Faction b, FactionRelationKind kind)
    {
        var ab = a.RelationWith(b);
        var ba = b.RelationWith(a);
        ab.kind = ba.kind = kind;
        ab.baseGoodwill = ba.baseGoodwill = kind == FactionRelationKind.Hostile ? -100 :
            kind == FactionRelationKind.Ally ? 100 : 0;
    }

    internal System.Action Snapshot()
    {
        var before = new List<Offer>(offers);
        return () => offers = before;
    }

    internal void Retire(int id) => offers.RemoveAll(offer => offer.from == id || offer.to == id);

    internal void Prune(AllianceGroups groups, List<AllianceGroups.Change> changes)
    {
        var seen = new HashSet<(int, int)>();
        offers.RemoveAll(o =>
        {
            if (!groups.ValidOffer(o.from, o.to, o.kind) ||
                changes.Any(c => AllianceGroups.Invalidates(c, o.from, o.to, o.kind))) return true;
            int a = groups.Members(o.from)[0], b = groups.Members(o.to)[0];
            return !seen.Add(a < b ? (a, b) : (b, a));
        });
    }

    public Offer Pending(Faction from, Faction to) =>
        offers.Find(o => Member(from, o.from) && Member(to, o.to));

    static bool Member(Faction faction, int id) => faction.loadID == id ||
        Find.FactionManager.GetById(id) is { } other && faction.RelationKindWith(other) == FactionRelationKind.Ally;

    public enum Action { Choose, Accept, Decline, Withdraw }

    public enum Result { Unchanged, Proposed, Changed }

    internal Result Update(AllianceGroups groups, Faction actor, Faction other, FactionRelationKind kind, Action action)
    {
        if (actor == other || kind is < FactionRelationKind.Hostile or > FactionRelationKind.Ally) return Result.Unchanged;
        var outgoing = Pending(actor, other);
        var incoming = Pending(other, actor);
        int a = actor.loadID, b = other.loadID;
        var previous = groups.Relation(a, b);
        switch (action)
        {
            case Action.Decline:
                if (incoming?.kind == kind) offers.Remove(incoming);
                return Result.Unchanged;
            case Action.Withdraw:
                if (outgoing?.kind == kind) offers.Remove(outgoing);
                return Result.Unchanged;
            case Action.Accept:
                if (incoming?.kind != kind || !groups.ValidOffer(a, b, kind)) return Result.Unchanged;
                break;
            case Action.Choose:
                if (previous == kind) return Result.Unchanged;
                if (kind > previous)
                {
                    if (outgoing != null || incoming != null || !groups.ValidOffer(a, b, kind)) return Result.Unchanged;
                    Propose(a, b, kind);
                    return Result.Proposed;
                }
                break;
            default: return Result.Unchanged;
        }

        groups.Choose(a, b, kind);
        return Result.Changed;
    }

    internal void Propose(int a, int b, FactionRelationKind kind) =>
        offers.Add(new Offer { from = a, to = b, kind = kind });
}
