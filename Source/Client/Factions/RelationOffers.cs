using System.Collections.Generic;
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
            var kind = ab?.kind ?? ba?.kind ?? FactionRelationKind.Neutral;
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

    public Offer Pending(Faction from, Faction to) =>
        offers.Find(o => o.from == from.loadID && o.to == to.loadID);

    public enum Action { Choose, Accept, Decline, Withdraw }

    public enum Result { Unchanged, Proposed, Changed }

    public Result Update(Faction actor, Faction other, FactionRelationKind kind, Action action)
    {
        if (actor == other || kind is < FactionRelationKind.Hostile or > FactionRelationKind.Ally) return Result.Unchanged;
        var outgoing = Pending(actor, other);
        var incoming = Pending(other, actor);
        var previous = actor.RelationKindWith(other);
        switch (action)
        {
            case Action.Decline:
                if (incoming?.kind == kind) offers.Remove(incoming);
                return Result.Unchanged;
            case Action.Withdraw:
                if (outgoing?.kind == kind) offers.Remove(outgoing);
                return Result.Unchanged;
            case Action.Accept:
                if (incoming?.kind != kind) return Result.Unchanged;
                break;
            case Action.Choose:
                if (previous == kind) return Result.Unchanged;
                if (kind > previous && incoming?.kind != kind)
                {
                    if (outgoing?.kind == kind) return Result.Unchanged;
                    offers.Remove(outgoing);
                    offers.Add(new Offer { from = actor.loadID, to = other.loadID, kind = kind });
                    return Result.Proposed;
                }
                break;
            default: return Result.Unchanged;
        }

        offers.Remove(outgoing);
        offers.Remove(incoming);
        Set(actor, other, kind);
        return Result.Changed;
    }
}
