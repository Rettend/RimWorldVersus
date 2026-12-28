using System;
using System.Collections.Generic;
using System.Linq;
using Kind = RimWorld.FactionRelationKind;

namespace Multiplayer.Client.Factions;

internal sealed class AllianceGroups
{
    internal readonly record struct Change(int A, int B, Kind Before, Kind After);

    readonly int[] ids;
    readonly Dictionary<(int, int), Kind> original = new();
    readonly Dictionary<(int, int), Kind> relations = new();

    internal AllianceGroups(IEnumerable<int> players, Func<int, int, Kind> relation)
    {
        ids = players.OrderBy(id => id).ToArray();
        foreach (var (a, b) in Pairs())
            original[(a, b)] = relations[(a, b)] = relation(a, b);
    }

    IEnumerable<(int, int)> Pairs()
    {
        foreach (int a in ids)
            foreach (int b in ids)
                if (a < b) yield return (a, b);
    }

    internal List<Change> Changes() => Pairs()
        .Where(p => original[p] != relations[p])
        .Select(p => new Change(p.Item1, p.Item2, original[p], relations[p])).ToList();

    internal Kind Relation(int a, int b) => a == b ? Kind.Ally : relations[a < b ? (a, b) : (b, a)];
    internal int[] Members(int a) => ids.Where(b => Relation(a, b) == Kind.Ally).ToArray();

    void Set(int a, int b, Kind kind) => relations[a < b ? (a, b) : (b, a)] = kind;

    internal int? Blocker(int a, int b)
    {
        var right = Members(b);
        foreach (int x in Members(a))
            foreach (int y in right)
                if (Relation(x, y) == Kind.Hostile) return y;
        return null;
    }

    internal void Choose(int a, int b, Kind kind)
    {
        if (Relation(a, b) == kind || a == b) return;
        var left = Members(a);
        var right = Members(b);
        if (kind == Kind.Ally)
        {
            if (Blocker(a, b) != null) return;
            foreach (int id in ids)
            {
                if (Relation(a, id) == Kind.Hostile)
                    foreach (int y in right) Set(id, y, Kind.Hostile);
                if (Relation(b, id) == Kind.Hostile)
                    foreach (int x in left) Set(id, x, Kind.Hostile);
            }
        }
        else if (Relation(a, b) == Kind.Ally)
        {
            foreach (int y in right)
                if (y != a) Set(a, y, kind);
            return;
        }

        foreach (int x in left)
            foreach (int y in right)
                Set(x, y, kind);
    }

    internal void Remove(int id)
    {
        foreach (int other in ids)
            if (id != other) Set(id, other, Kind.Neutral);
    }

    internal void Normalize()
    {
        var links = Pairs().Where(p => relations[p] == Kind.Ally).ToList();
        foreach (var link in links) relations[link] = Kind.Neutral;
        foreach (var (a, b) in links) Choose(a, b, Kind.Ally);
    }

    internal bool ValidOffer(int from, int to, Kind kind)
    {
        if (!ids.Contains(from) || !ids.Contains(to)) return false;
        return kind switch
        {
            Kind.Ally => Relation(from, to) == Kind.Neutral && Blocker(from, to) == null,
            Kind.Neutral => Relation(from, to) == Kind.Hostile,
            _ => false
        };
    }

    internal static bool Invalidates(Change change, int from, int to, Kind kind) =>
        (change.A == from || change.B == from || change.A == to || change.B == to) &&
        (kind == Kind.Ally || change.Before == Kind.Ally || change.After == Kind.Ally);

    internal List<int> Arrive(int actor, IEnumerable<(int id, Kind kind)> choices)
    {
        var selected = choices.Where(c => c.id != actor && ids.Contains(c.id)).OrderBy(c => c.id).ToList();
        foreach (var (id, kind) in selected)
            if (kind == Kind.Hostile) Choose(actor, id, kind);

        var offers = new List<int>();
        foreach (var (id, kind) in selected)
            if (kind == Kind.Ally && ValidOffer(actor, id, kind) && offers.All(other => Relation(id, other) == Kind.Neutral))
                offers.Add(id);
        return offers;
    }
}
