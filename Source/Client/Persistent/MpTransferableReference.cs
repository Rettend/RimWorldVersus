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

    internal static void Discard(ISessionWithTransferables session, System.Predicate<Transferable> stale = null)
    {
        if (SyncFields.SyncTradeableCount is SyncField field)
            SyncFieldUtil.bufferedChanges[field].RemoveAll((key, _) => key.target is MpTransferableReference reference &&
                reference.session == session && (stale == null || stale(reference.transferable)));
    }

    public override int GetHashCode() => transferable.GetHashCode();
    public override bool Equals(object obj) => obj is MpTransferableReference tr && tr.transferable == transferable;
}
