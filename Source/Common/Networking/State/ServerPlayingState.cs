using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common
{
    public class ServerPlayingState(ConnectionBase conn) : MpConnectionState(conn)
    {
        [PacketHandler(Packets.Client_WorldReady)]
        public void HandleWorldReady(ByteReader data)
        {
            Player.UpdateStatus(PlayerStatus.Playing);
        }

        [PacketHandler(Packets.Client_RequestRejoin)]
        public void HandleRejoin(ByteReader data)
        {
            if (Server.settings.multifaction)
                Server.factions.Request(Player, Player, Server.factions.Home(Player), false);
            Player.UpdateStatus(PlayerStatus.Simulating);
            Server.freezeManager.Tick();
            connection.ChangeState(ConnectionStateEnum.ServerLoading);
            Player.ResetTimeVotes();
        }

        [TypedPacketHandler]
        public void HandleDesynced(ClientDesyncedPacket packet) =>
            Server.playerManager.OnDesync(Player, packet.tick, packet.diffAt);

        [TypedPacketHandler]
        public void HandleTraces(ClientTracesPacket packet)
        {
            if (!Player.IsHost) return;
            Server.GetPlayer(packet.playerId)?.SendPacket(ServerTracesPacket.Transfer(packet.rawTraces));
        }

        [TypedPacketHandler]
        public void HandleClientCommand(ClientCommandPacket packet)
        {
            int? mapToResync = null;

            if (packet.type == CommandType.PlayerCount)
            {
                ByteReader reader = new ByteReader(packet.data);
                var prevMapId = reader.ReadInt32();
                var newMapId = reader.ReadInt32();
                if (Player.currentMapId != prevMapId)
                    ServerLog.Error($"Inconsistent player {Player.Username} map. Last known map: {Player.currentMapId}, " +
                                    $"however received command with transition: {prevMapId} -> {newMapId}");
                Player.currentMapId = newMapId;
                Player.hasReportedCurrentMap = true;

                if (Server.CanUseStandaloneMapStreaming(newMapId))
                    mapToResync = newMapId;
            }

            // todo check if map id is valid for the player

            Server.commands.Send(packet.type, Player.FactionId, packet.mapId, packet.data, Player);

            if (mapToResync is int currentMapId)
                Server.SendMapResponse(Player, currentMapId);
        }

        private readonly CommsLimit chat = new(6), pings = new(6);

        private void Relay<T>(T packet, int[] factions) where T : struct, IPacket
        {
            foreach (var recipient in Server.PlayingPlayers)
                if (!recipient.IsArbiter && (recipient == Player || factions.Length == 0 || factions.Contains(recipient.FactionId)))
                    recipient.SendPacket(packet);
        }

        public const int MaxChatMsgLength = 128;

        [TypedPacketHandler]
        public void HandleChat(ClientChatPacket packet)
        {
            Player.helpOnlyUsableCommands = packet.helpOnlyUsableCommands;

            if (Player.IsArbiter || !CommsPolicy.ValidText(packet.msg) || !CommsPolicy.Valid(packet.factions)) return;
            var msg = packet.msg.Trim();

            if (msg[0] == '/')
            {
                var cmd = msg[1..];
                Server.HandleChatCommand(Player, cmd);
            }
            else if (chat.Admit(Environment.TickCount64))
            {
                if (packet.factions.Length == 0) ServerLog.Detail($"[Chat] {connection.username}: {msg}");
                Relay(new ServerChatPacket { playerId = Player.id, msg = msg, allies = packet.factions.Length > 0 }, packet.factions);
            }
        }

        [PacketHandler(Packets.Client_WorldDataUpload, allowFragmented: true)]
        public void HandleWorldDataUpload(ByteReader data)
        {
            // On standalone, accept from any playing client; otherwise only host/arbiter
            if (!Server.IsStandaloneServer && (Server.ArbiterPlaying ? !Player.IsArbiter : !Player.IsHost))
                return;

            ServerLog.Detail($"Got world upload {data.Left}");

            Server.worldData.mapData = new Dictionary<int, byte[]>();

            int maps = data.ReadInt32();
            for (int i = 0; i < maps; i++)
            {
                int mapId = data.ReadInt32();
                Server.worldData.mapData[mapId] = data.ReadPrefixedBytes();
            }

            Server.worldData.savedGame = data.ReadPrefixedBytes();
            Server.worldData.sessionData = data.ReadPrefixedBytes();

            if (Server.worldData.CreatingJoinPoint)
                Server.worldData.EndJoinPointCreation();
        }

        [TypedPacketHandler]
        public void HandleStandaloneWorldSnapshot(ClientStandaloneWorldSnapshotPacket packet)
        {
            if (!Server.IsStandaloneServer)
                return;

            if (!Player.IsPlaying)
                return;

            var accepted = Server.worldData.TryAcceptStandaloneWorldSnapshot(Player, packet.tick,
                packet.worldData, packet.sessionData, packet.sha256Hash);

            if (accepted)
            {
                ServerLog.Detail(
                    $"Accepted standalone world snapshot tick={packet.tick} from {Player.Username}");
            }
            else
            {
                ServerLog.Detail(
                    $"Rejected standalone world snapshot tick={packet.tick} from {Player.Username}");
            }
        }

        [TypedPacketHandler]
        public void HandleStandaloneMapSnapshot(ClientStandaloneMapSnapshotPacket packet)
        {
            if (!Server.IsStandaloneServer)
                return;

            if (!Player.IsPlaying)
                return;

            var accepted = Server.worldData.TryAcceptStandaloneMapSnapshot(Player, packet.mapId, packet.tick,
                packet.mapData, packet.sha256Hash);

            if (accepted)
            {
                ServerLog.Detail(
                    $"Accepted standalone map snapshot map={packet.mapId} tick={packet.tick} from {Player.Username}");
            }
            else
            {
                ServerLog.Detail(
                    $"Rejected standalone map snapshot map={packet.mapId} tick={packet.tick} from {Player.Username}");
            }
        }

        [TypedPacketHandler]
        public void HandleCursor(ClientCursorPacket clientPacket)
        {
            if (Player.lastCursorTick == Server.NetTimer) return; // policy
            Player.lastCursorTick = Server.NetTimer;

            var serverPacket = new ServerCursorPacket(Player.id, clientPacket);
            Server.SendToIngame(serverPacket, reliable: false, excluding: Player);
        }

        [TypedPacketHandler]
        public void HandleSelected(ClientSelectedPacket packet) =>
            Server.SendToPlaying(new ServerSelectedPacket(Player.id, packet), excluding: Player);

        [TypedPacketHandler]
        public void HandlePing(ClientPingLocPacket packet)
        {
            if (Player.IsArbiter || !packet.Valid || !pings.Admit(Environment.TickCount64)) return;
            Relay(new ServerPingLocPacket(Player.id, packet), packet.factions);
        }

        [TypedPacketHandler]
        public void HandleClientKeepAlive(ClientKeepAlivePacket packet)
        {
            Player.ticksBehind = packet.ticksBehind;
            Player.ticksBehindReceivedAt = Server.gameTimer;
            Player.simulating = packet.simulating;
            Player.keepAliveAt = Server.NetTimer;

            if (Player.IsHost)
                Server.workTicks = packet.workTicks;

            var idMatched = Player.keepAliveId == packet.id;
            connection.OnKeepAliveArrived(idMatched);
            if (idMatched) Player.keepAliveId++;
        }

        [TypedPacketHandler]
        public void HandleDesyncCheck(ClientSyncInfoPacket packet)
        {
            var arbiter = Server.ArbiterPlaying;
            if (arbiter ? !Player.IsArbiter : !Player.IsHost) return; // policy

            // Keep at most 10 sync infos
            Server.worldData.syncInfos.Add(packet.rawSyncOpinion);
            if (Server.worldData.syncInfos.Count > 10)
                Server.worldData.syncInfos.RemoveAt(0);

            foreach (var p in Server.PlayingPlayers.Where(p => !p.IsArbiter && (arbiter || !p.IsHost)))
                p.conn.SendFragmented(new ServerSyncInfoPacket { rawSyncOpinion = packet.rawSyncOpinion }.Serialize());
        }

        [TypedPacketHandler]
        public void HandleFreeze(ClientFreezePacket packet)
        {
            Player.frozen = packet.freeze;

            if (!packet.freeze)
                Player.unfrozenAt = Server.NetTimer;
        }

        [TypedPacketHandler]
        public void HandleSharedMapSetup(ClientSharedMapSetupPacket packet)
        {
            var freeze = Server.freezeManager;
            if (packet.cancelOwner >= 0)
            {
                freeze.CancelSetup(Player, packet.cancelOwner, packet.requestId);
                return;
            }
            if (!packet.begin)
            {
                Server.freezeManager.EndSharedMapSetup(Player, packet.mapId, packet.requestId);
                return;
            }
            bool granted = (!packet.renew || freeze.HoldsSetup(Player, packet.mapId)) &&
                freeze.TryBeginSharedMapSetup(Player, packet.mapId, packet.requestId);
            if (granted)
                Player.SendPacket(freeze.State);
            bool unknownMap = packet.mapId != ScheduledCommand.Global && !Server.worldData.mapData.ContainsKey(packet.mapId);
            Player.SendPacket(new ServerSharedMapSetupPacket(granted, packet.mapId, Server.gameTimer, packet.requestId, unknownMap));
        }

        [TypedPacketHandler]
        public void HandleAutosaving(ClientAutosavingPacket packet)
        {
            var forceJoinPoint = packet.reason == JoinPointRequestReason.Save;

            ServerLog.Detail(
                $"Received Client_Autosaving from {Player.Username}, standalone={Server.IsStandaloneServer}, " +
                $"isHost={Player.IsHost}, reason={packet.reason}, force={forceJoinPoint}");

            // On standalone, any playing client can trigger a join point (always, regardless of settings)
            // On hosted, only the host can trigger and only if the Autosave flag is set
            if (Server.IsStandaloneServer ||
                (Player.IsHost && Server.settings.autoJoinPoint.HasFlag(AutoJoinPointFlags.Autosave)))
                Server.worldData.TryStartJoinPointCreation(forceJoinPoint, sourcePlayer: Player);
        }

        [TypedPacketHandler]
        public void HandleDebug(ClientDebugPacket _)
        {
            if (!Server.commands.CanUseDevMode(Player))
                return;

            Server.worldData.mapCmds.Clear();
            Server.gameTimer = Server.startingTimer;

            Server.SendToPlaying(new ServerDebugPacket());
        }

        [TypedPacketHandler]
        public void HandleSetFaction(ClientSetFactionPacket packet)
        {
            if (Server.GetPlayer(packet.playerId) is { } player &&
                !Server.factions.Request(Player, player, packet.factionId, packet.transfer))
                Player.SendPacket(new ServerNotificationPacket("MpVersusFactionOwned"));
        }

        [TypedPacketHandler]
        public void HandleFactionCreated(ClientFactionCreatedPacket packet) =>
            Server.factions.Complete(Player, packet.sequence, packet.factionId);

        [TypedPacketHandler]
        public void HandleFrameTime(ClientFrameTimePacket packet) => Player.frameTime = packet.frameTime;
    }
}
