using System.Linq;
using Multiplayer.Common.Networking.Packet;
using Verse;

namespace Multiplayer.Common
{
    public class FreezeManager
    {
        private bool frozen;
        private bool waitingForPlayers;
        private int? setupOwner;
        private int setupMap;
        private int setupRequest;
        private readonly System.Collections.Generic.List<ServerPlayer> deferredResets = new();
        private int renewedAt;
        private int announcedOwner = -1;
        public const int LeaseTicks = 120 * MultiplayerServer.NetTicksPerSecond;
        public bool SettingUp => setupOwner.HasValue;
        public int OwnerId => setupOwner ?? -1;
        public int RequestId => setupRequest;
        public ServerFreezePacket State => new(frozen, Server.gameTimer, waitingForPlayers, OwnerId, setupRequest);

        public bool HoldsSetup(ServerPlayer player, int mapId) =>
            setupOwner == player.id && setupMap == mapId && ValidHolder(player) && Server.NetTimer - renewedAt < LeaseTicks;

        private bool ValidHolder(ServerPlayer? player) =>
            player is { IsPlaying: true, status: PlayerStatus.Playing } && player.FactionId == Server.worldData.spectatorFactionId;

        internal void DeferReset(ServerPlayer player) => deferredResets.Add(player);

        public void CancelSetup(ServerPlayer host, int ownerId, int requestId)
        {
            if (host.IsHost && setupOwner == ownerId && requestId == setupRequest)
            {
                setupOwner = null;
                Tick();
            }
        }

        public bool Frozen => frozen;
        public bool WaitingForPlayers => waitingForPlayers;

        public MultiplayerServer Server { get; }

        public FreezeManager(MultiplayerServer server)
        {
            Server = server;
        }

        private const int MaxFreezeWaitTime = GenTicks.TicksPerRealSecond * 10; // 10 seconds

        public bool TryBeginSharedMapSetup(ServerPlayer player, int mapId, int requestId = 0)
        {
            if (!Server.settings.multifaction || Server.worldData.CreatingJoinPoint || !ValidHolder(player) ||
                mapId != ScheduledCommand.Global && !Server.worldData.mapData.ContainsKey(mapId) ||
                setupOwner.HasValue && (setupOwner != player.id || setupMap != mapId || setupRequest != requestId))
                return false;

            renewedAt = Server.NetTimer;
            setupOwner = player.id;
            setupMap = mapId;
            setupRequest = requestId;
            Tick();
            return true;
        }

        public void EndSharedMapSetup(ServerPlayer player, int mapId, int requestId = 0)
        {
            if (setupOwner != player.id || setupMap != mapId || setupRequest != requestId)
                return;
            setupOwner = null;
            Tick();
        }

        public void Tick()
        {
            if (setupOwner.HasValue)
            {
                var owner = Server.GetPlayer(setupOwner.Value);
                // Disconnection, rejoin and desync cannot strand a setup lock.
                if (!ValidHolder(owner) || Server.NetTimer - renewedAt >= LeaseTicks)
                    setupOwner = null;
            }
            if (!SettingUp && deferredResets.Count != 0)
            {
                foreach (var player in deferredResets)
                    player.ResetTimeVotes();
                deferredResets.Clear();
            }
            bool wasWaiting = waitingForPlayers;
            var hostPlayer = Server.PlayingPlayers.FirstOrDefault(p => p.IsHost);

            if (hostPlayer != null)
            {
                // Host is present: freeze/unfreeze follows the host's state
                if (!waitingForPlayers && hostPlayer.frozen)
                    waitingForPlayers = true;

                if (waitingForPlayers && !hostPlayer.frozen && (!Server.PlayingPlayers.Any(p => p.frozen) || Server.NetTimer - hostPlayer.unfrozenAt > MaxFreezeWaitTime))
                    waitingForPlayers = false;
            }
            else
            {
                // Host is absent: unfreeze if any player is active
                if (waitingForPlayers && Server.PlayingPlayers.Any())
                    waitingForPlayers = false;
            }

            // Setup holds stop simulation without being a network wait. Keep
            // native waits independent, including while a setup hold is active.
            bool shouldFreeze = setupOwner.HasValue || waitingForPlayers;
            if (frozen != shouldFreeze || wasWaiting != waitingForPlayers || announcedOwner != OwnerId)
            {
                frozen = shouldFreeze;
                announcedOwner = OwnerId;
                Server.SendToPlaying(State);
            }
        }
    }
}
