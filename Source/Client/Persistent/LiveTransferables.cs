using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Persistent;

internal static class LiveTransferables
{
    internal static bool Append(List<int> selection, List<Thing> things, int left)
    {
        if (left <= 0) return left == 0;
        foreach (var thing in things)
        {
            if (thing.DestroyedOrNull() || thing.stackCount <= 0) return false;
            int take = Math.Min(thing.stackCount, left);
            selection.Add(thing.thingIDNumber);
            selection.Add(take);
            left -= take;
            if (left == 0) return true;
        }
        return false;
    }

    internal static int[] Snapshot(List<TransferableOneWay> rows, ISessionWithTransferables editing = null)
    {
        var selection = new List<int>();
        foreach (var row in rows)
        {
            int count = editing == null ? row.CountToTransfer : new MpTransferableReference(editing, row).EditedCount;
            if (!Append(selection, row.things, count)) return null;
        }
        return selection.ToArray();
    }

    internal static List<TransferableOneWay> Preview(ISessionWithTransferables session, List<TransferableOneWay> rows)
    {
        if (!SyncFieldUtil.FlushSession(session)) return null;
        var preview = new List<TransferableOneWay>(rows.Count);
        foreach (var row in rows)
        {
            int count = new MpTransferableReference(session, row).EditedCount;
            if (!row.HasAnyThing || count != row.ClampAmount(count)) return null;
            var copy = new TransferableOneWay { things = row.things, interactive = row.interactive };
            copy.ForceTo(count);
            preview.Add(copy);
        }
        return preview;
    }

    internal static void Submit(this ISessionWithTransferables session, List<TransferableOneWay> rows, Action<int[]> confirm)
    {
        if (SyncFieldUtil.FlushSession(session))
            confirm(Snapshot(rows, session));
    }

    internal static void BindWidgets(List<TransferableOneWay> rows, TransferableOneWayWidget pawns,
        TransferableOneWayWidget items, TransferableOneWayWidget supplies = null)
    {
        pawns.sections.Clear();
        CaravanUIUtility.AddPawnsSections(pawns, rows);
        items.sections.Clear();
        if (supplies == null)
        {
            items.AddSection(null, rows.Where(row => row.ThingDef.category != ThingCategory.Pawn));
            return;
        }

        supplies.sections.Clear();
        items.AddSection(null, rows.Where(row => CaravanUIUtility.GetTransferableCategory(row) == CaravanUIUtility.TransferableCategory.Item));
        supplies.AddSection(null, rows.Where(row => CaravanUIUtility.GetTransferableCategory(row) == CaravanUIUtility.TransferableCategory.TravelSupplies));
    }

    internal static void Refresh(ISessionWithTransferables session, ref List<TransferableOneWay> rows, List<TransferableOneWay> fresh)
    {
        var previous = new Dictionary<Thing, TransferableOneWay>();
        foreach (var row in rows)
            if (row.AnyThing != null) previous.TryAdd(row.AnyThing, row);

        bool changed = rows.Count != fresh.Count;
        var retained = new Dictionary<Transferable, int>();
        for (int i = 0; i < fresh.Count; i++)
        {
            var next = fresh[i];
            if (next.AnyThing == null || !previous.TryGetValue(next.AnyThing, out var old))
            {
                next.ForceTo(0);
                changed = true;
                continue;
            }

            // Only keep quantities supplied by the same stacks, in vanilla transfer order.
            int limit = TransferPlan.SharedCapacity(old.things, next.things, t => t.stackCount);
            retained.Add(old, limit);
            changed |= i >= rows.Count || rows[i] != old || !old.things.SequenceEqual(next.things);
            old.things = next.things;
            if (old.CountToTransfer > limit) old.ForceTo(limit);
            fresh[i] = old;
        }

        MpTransferableReference.Discard(session, row => !retained.TryGetValue(row, out int limit) ||
            new MpTransferableReference(session, row).EditedCount > limit);
        if (changed) rows = fresh;
    }

    private static IEnumerable<(int, int, int)> Stock(List<TransferableOneWay> rows)
    {
        for (int i = 0; i < rows.Count; ++i)
            foreach (var thing in rows[i].things)
                yield return thing.DestroyedOrNull() ? (-1, 0, i) : (thing.thingIDNumber, thing.stackCount, i);
    }

    internal static bool Restore(int[] request, List<TransferableOneWay> rows, Faction owner, bool loading = false)
    {
        var counts = new int[rows.Count];
        if (!TransferPlan.Match(request, Stock(rows), counts)) return false;
        for (int i = 0; i < rows.Count; ++i)
        {
            if (counts[i] != rows[i].ClampAmount(counts[i])) return false;
            rows[i].ForceTo(counts[i]);
        }
        if (!Factions.SendablePawns.Validate(rows, owner)) return false;
        if (loading && Factions.PlayerRelations.Active)
            foreach (var row in rows)
            {
                if (row.CountToTransfer <= 0 || row.AnyThing is Pawn ||
                    Factions.AlliedStorage.Current(row.AnyThing.MapHeld) is not { allies.Length: > 0 }) continue;
                int left = row.CountToTransfer;
                int end = 0;
                while (left > 0) left -= row.things[end++].stackCount;
                if (end < row.things.Count) row.things.RemoveRange(end, row.things.Count - end);
            }
        return true;
    }

    internal static bool Unchanged(int[] request, List<TransferableOneWay> rows) =>
        request != null && Snapshot(rows) is { } current && request.SequenceEqual(current);

    internal static void Expose(ISessionWithTransferables session, ref List<TransferableOneWay> rows)
    {
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            // Vanilla removes destroyed things while saving, so check the row type first.
            var kept = rows.Where(row => row.things.Any(t => !t.DestroyedOrNull()) ||
                row.CountToTransfer > 0 && row.AnyThing is Pawn).ToList();
            if (kept.Count != rows.Count)
            {
                MpTransferableReference.Discard(session, row => !kept.Contains(row));
                rows = kept;
            }
        }
        Scribe_Collections.Look(ref rows, "transferables", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
            rows.RemoveAll(row => !row.HasAnyThing && row.CountToTransfer == 0);
    }

    internal static bool MissingPawn(List<TransferableOneWay> rows, Predicate<Pawn> present)
    {
        foreach (var row in rows)
        {
            if (row.CountToTransfer == 0) continue;
            if (!row.HasAnyThing) return true;
            if (row.AnyThing is not Pawn) continue;
            if (row.CountToTransfer > row.things.Count) return true;
            for (int i = 0; i < row.CountToTransfer; ++i)
                if (row.things[i] is not Pawn pawn || pawn.Dead || !present(pawn)) return true;
        }
        return false;
    }
}
