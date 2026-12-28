using System.Runtime.CompilerServices;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Persistent;

public class MpTransferableReference
{
    public ISessionWithTransferables session;
    public Transferable transferable;

    public MpTransferableReference(ISessionWithTransferables session, Transferable transferable)
    {
        this.session = session;
        this.transferable = transferable;
    }

    public int CountToTransfer
    {
        get => transferable.CountToTransfer;
        set => transferable.CountToTransfer = value;
    }

    internal static bool Pending(ISessionWithTransferables session)
    {
        foreach (var entry in SyncFieldUtil.bufferedChanges[(SyncField)SyncFields.SyncTradeableCount])
            if (entry.Key.target is MpTransferableReference reference && reference.session == session &&
                !Equals(reference.CountToTransfer, entry.Value.toSend))
                return true;
        return false;
    }

    private BufferData Buffered => SyncFieldUtil.bufferedChanges[(SyncField)SyncFields.SyncTradeableCount]
        .TryGetValue(new BufferTarget(this, null), out var buffered) ? buffered : null;

    internal int EditedCount => Buffered?.toSend is int count ? count : CountToTransfer;

    internal void Edit(int count)
    {
        if (!Multiplayer.ShouldSync || Multiplayer.IsReplay || Multiplayer.GhostMode) return;
        SyncFieldUtil.BufferChange((SyncField)SyncFields.SyncTradeableCount, new BufferTarget(this, null),
            CountToTransfer, count, Buffered);
    }

    internal static void Reset(ISessionWithTransferables session, System.Action reset)
    {
        if (!Multiplayer.ShouldSync || Multiplayer.IsReplay || Multiplayer.GhostMode) return;
        SyncFieldUtil.FlushSession(session, discard: true);
        reset();
    }

    internal static void Discard(ISessionWithTransferables session, System.Predicate<Transferable> stale = null)
    {
        if (stale == null)
            SyncFieldUtil.FlushSession(session, discard: true);
        else if (SyncFields.SyncTradeableCount is SyncField field)
            SyncFieldUtil.bufferedChanges[field].RemoveAll((key, _) => key.target is MpTransferableReference reference &&
                reference.session == session && stale(reference.transferable));
    }

    // Vanilla hashes a row by its first item, which can change during a stock refresh.
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(transferable);
    public override bool Equals(object obj) => obj is MpTransferableReference tr && tr.session == session && tr.transferable == transferable;
}
