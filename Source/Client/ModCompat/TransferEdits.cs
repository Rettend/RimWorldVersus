using System;
using Multiplayer.API;

namespace Multiplayer.Client.ModCompat;

internal static class TransferEdits
{
    private static readonly Func<ISessionWithTransferables, bool, bool> flush =
        typeof(SyncFieldUtil).GetMethod("FlushSession", [typeof(ISessionWithTransferables), typeof(bool)])
            ?.CreateDelegate<Func<ISessionWithTransferables, bool, bool>>();

    internal static bool Available => flush != null;

    internal static bool Flush(ISessionWithTransferables session, bool discard) => flush?.Invoke(session, discard) ?? true;
}
