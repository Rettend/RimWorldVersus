using System;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// A server-owned pause specifically for the local native setup preview. Ordinary
// Client_Freeze permissions and host long-event freeze behavior are unchanged.
static class SharedMapSetupLock
{
    static ConnectionBase connection;
    static int mapId;
    static int requestId;
    static int sequence;
    static int? frozenAt;
    static Action open;
    static long renewAt;
    internal static string OwnerName => Multiplayer.session.GetPlayerInfo(Multiplayer.session.setupOwner)?.username;

    internal static void CheckOwner()
    {
        if (connection != null && frozenAt.HasValue && (Multiplayer.session.setupOwner != Multiplayer.session.playerId ||
            Multiplayer.session.setupRequest != requestId))
        {
            Cancel();
            Messages.Message("MpVersusSetupEnded".Translate(), MessageTypeDefOf.RejectInput, false);
        }
    }

    internal static Action cleanup;

    public static void Acquire(int targetMap, Action openPages)
    {
        if (connection != null)
        {
            Messages.Message("MpVersusFactionSetupAlreadyOpen".Translate(), MessageTypeDefOf.RejectInput, false);
            return;
        }
        connection = Multiplayer.Client;
        mapId = targetMap;
        int request = requestId = ++sequence;
        open = openPages;
        connection.Send(new ClientSharedMapSetupPacket(true, mapId, request));
        OnMainThread.Schedule(() => Poll(request), 0.05f);
    }

    public static void Handle(ServerSharedMapSetupPacket packet)
    {
        if (connection == null || Multiplayer.Client != connection || packet.mapId != mapId || packet.requestId != requestId)
            return;
        if (!packet.granted)
        {
            Cancel();
            Messages.Message((packet.unknownMap ? "MpVersusWaitForJoinPoint" : "MpVersusFactionSetupUnavailable").Translate(), MessageTypeDefOf.RejectInput, false);
            return;
        }
        frozenAt = packet.gameTimer;
        renewAt = Multiplayer.clock.ElapsedMilliseconds + 10000;
    }

    static void Poll(int request)
    {
        if (connection == null || request != requestId)
            return;
        if (Multiplayer.Client != connection || connection.State != ConnectionStateEnum.ClientPlaying || Multiplayer.session.desynced)
        {
            Cancel();
            return;
        }
        if (frozenAt.HasValue && Multiplayer.clock.ElapsedMilliseconds >= renewAt)
        {
            renewAt = Multiplayer.clock.ElapsedMilliseconds + 10000;
            connection.Send(new ClientSharedMapSetupPacket(true, mapId, requestId, renew: true));
        }
        // Catch up through all earlier commands before introducing any preview
        // objects. The freeze acknowledgement alone is not sufficient.
        if (open != null && frozenAt.HasValue && TickPatch.Timer >= frozenAt && TickPatch.Frozen)
        {
            var action = open;
            open = null;
            try { action(); }
            catch
            {
                Cancel();
                throw;
            }
        }
        if (connection != null)
            OnMainThread.Schedule(() => Poll(request), 0.05f);
    }

    public static void Cancel()
    {
        var action = cleanup;
        cleanup = null;
        try
        {
            // Page cleanup owns release, and may defer it until its active
            // draw unwinds. Do not unfreeze while preview state is still live.
            if (action != null)
                action();
            else
                Release();
        }
        catch (Exception error)
        {
            MarkUnsafeState();
            Log.Error($"Faction setup cleanup failed; rejoin from a saved game: {error}");
            Release();
        }
    }

    internal static void MarkUnsafeState()
    {
        if (Multiplayer.session == null || Multiplayer.session.desynced)
            return;
        Multiplayer.session.desynced = true;
        if (!Multiplayer.IsReplay && Multiplayer.Client?.State == ConnectionStateEnum.ClientPlaying)
            Multiplayer.Client.Send(new ClientDesyncedPacket(TickPatch.Timer, -1));
    }

    public static void Release()
    {
        var previous = connection;
        int previousMap = mapId;
        int previousRequest = requestId;
        connection = null;
        frozenAt = null;
        open = null;
        cleanup = null;
        if (previous != null && Multiplayer.Client == previous && previous.State == ConnectionStateEnum.ClientPlaying)
            previous.Send(new ClientSharedMapSetupPacket(false, previousMap, previousRequest));
    }
}
