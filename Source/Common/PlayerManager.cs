using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common
{
    public class PlayerManager
    {
        private MultiplayerServer server;
        const long ThrottleMillis = 1000;
        private Dictionary<object, long> lastConnection = new();
        private Stopwatch clock = Stopwatch.StartNew();

        public List<ServerPlayer> Players { get; } = new();

        public IEnumerable<ServerPlayer> JoinedPlayers => Players.Where(p => p.HasJoined);
        public IEnumerable<ServerPlayer> PlayingPlayers => Players.Where(p => p.IsPlaying);

        public PlayerManager(MultiplayerServer server)
        {
            this.server = server;
        }

        public void SendLatencies() =>
            server.SendToPlaying(
                ServerPlayerListPacket.Latencies(JoinedPlayers.Select(p => p.LatencyPacket())));

        // id can be an IPAddress or CSteamID
        public MpDisconnectReason? OnPreConnect(object id)
        {
            if (server.FullyStarted is false && !server.BootstrapMode)
                return MpDisconnectReason.ServerStarting;

            if (id is IPAddress addr && IPAddress.IsLoopback(addr))
                return null;

            if (server.settings.maxPlayers > 0 &&
                Players.Count(p => !p.IsArbiter) > server.settings.maxPlayers)
                return MpDisconnectReason.ServerFull;

            if (lastConnection.TryGetValue(id, out var last) && clock.ElapsedMilliseconds - last < ThrottleMillis)
                return MpDisconnectReason.Throttled;

            lastConnection[id] = clock.ElapsedMilliseconds;

            return null;
        }

        public MpDisconnectReason? ReserveName(ServerPlayer incoming, string username)
        {
            if (Players.Any(p => p != incoming && p.Username != username && SameName(p.Username, username)))
                return MpDisconnectReason.UsernameAlreadyOnline;

            var previous = GetPlayer(username);
            if (previous != null && previous != incoming)
            {
                bool sameAddress = previous.conn is LiteNetConnection oldPeer && incoming.conn is LiteNetConnection newPeer &&
                    oldPeer.peer.Address.Equals(newPeer.peer.Address);
                bool sameSteam = previous.steamId != 0 && incoming.steamId == previous.steamId;
                bool stale = server.NetTimer - previous.lastReceivedAt >= 6 * MultiplayerServer.NetTicksPerSecond;
                if (previous.IsHost || previous.IsArbiter || (previous.steamId != 0 && !sameSteam) ||
                    (!sameSteam && !sameAddress && !stale))
                    return MpDisconnectReason.UsernameAlreadyOnline;
                previous.Disconnect(MpDisconnectReason.ClientLeft);
            }

            if (!incoming.IsArbiter && server.settings.maxPlayers > 0 &&
                Players.Count(p => p != incoming && !p.IsArbiter && p.Username != null) >= server.settings.maxPlayers)
                return MpDisconnectReason.ServerFull;

            incoming.conn.username = username;
            return null;
        }

        internal string? Rename(ServerPlayer player, string name)
        {
            if (!Players.Contains(player) || !player.hasJoined || !player.IsPlaying || player.status != PlayerStatus.Playing || player.IsArbiter)
                return "Only players who have finished joining can change names.";
            if (MultiplayerServer.ValidateUsername(name) != null)
                return "Use 3–15 letters, numbers or underscores.";

            var previous = new ColonyOwner(player);
            if (previous.Name == name) return "That's already your name.";
            if (server.factions.Creating(previous)) return "Finish creating your colony first.";
            if (Players.Any(p => p != player && SameName(p.Username, name)) ||
                !player.IsHost && SameName(server.hostUsername, name) || server.factions.Reserved(name, previous))
                return "That name is taken.";

            bool host = player.IsHost;
            if (host) server.hostUsername = name;
            player.conn.username = name;
            givenColors.Remove(previous.Name);
            givenColors[name] = player.color;
            server.factions.Rename(previous, name, host);
            server.SendToPlaying(ServerPlayerListPacket.Rename(player.id, name));
            var message = ServerChatPacket.Create($"{previous.Name} is now {name}.");
            foreach (var recipient in JoinedPlayers)
                recipient.SendPacket(message);
            return null;
        }

        internal static bool SameName(string? left, string right) =>
            string.Equals(left, right, System.StringComparison.OrdinalIgnoreCase);

        private int nextPlayerId;

        public ServerPlayer OnConnected(ConnectionBase conn)
        {
            if (conn.serverPlayer != null)
                ServerLog.Error($"Connection {conn} already has a server player");

            conn.serverPlayer = new ServerPlayer(nextPlayerId++, conn) { lastReceivedAt = server.NetTimer };
            Players.Add(conn.serverPlayer);
            ServerLog.Log($"New connection: {conn}");

            return conn.serverPlayer;
        }

        public void SetDisconnected(ConnectionBase conn, MpDisconnectReason reason)
        {
            if (conn.State == ConnectionStateEnum.Disconnected) return;

            conn.StateObj?.OnDisconnect();

            ServerPlayer player = conn.serverPlayer;
            Players.Remove(player);
            if (server.IsStandaloneServer) server.factions.Disconnected(player);

            if (server.worldData.CreatingJoinPoint && (player.IsHost || !Players.Any(p => p.hasJoined)))
            {
                server.worldData.AbortJoinPointCreation();
                ServerLog.Log("Aborted join point creation because no players remain.");
            }

            if (player.hasJoined)
            {
                // Send PlayerCount command to remove the player from their last known map
                if (player.currentMapId != -1)
                {
                    byte[] playerCountData = ByteWriter.GetBytes(player.currentMapId, -1); // previousMap: player's map, newMap: -1 (disconnected)
                    server.commands.Send(CommandType.PlayerCount, ScheduledCommand.NoFaction, ScheduledCommand.Global, playerCountData);
                }
                if (!player.IsArbiter) server.factions.CancelIfVacant(player.FactionId);

                server.SendNotification("MpPlayerDisconnected", conn.username);
                server.SendChat($"{conn.username} has left.");

                server.SendToPlaying(ServerPlayerListPacket.Remove(player.id));

                player.ResetTimeVotes();
            }

            conn.ChangeState(ConnectionStateEnum.Disconnected);

            ServerLog.Log($"Disconnected ({reason}): {conn}");
        }

        public void OnDesync(ServerPlayer player, int tick, int diffAt)
        {
            player.UpdateStatus(PlayerStatus.Desynced);
            server.HostPlayer.SendPacket(ServerTracesPacket.Request(tick, diffAt, player.id));

            player.ResetTimeVotes();

            if (server.settings.pauseOnDesync)
                server.commands.PauseAll();

            if (server.settings.autoJoinPoint.HasFlag(AutoJoinPointFlags.Desync))
                server.worldData.TryStartJoinPointCreation(true);
        }

        public static ColorRGB[] PlayerColors =
        {
            new(0,125,255),
            new(255,0,0),
            new(0,255,45),
            new(255,0,150),
            new(80,250,250),
            new(200,255,75),
            new(100,0,75)
        };

        public static Dictionary<string, ColorRGB> givenColors = new();

        public void OnJoin(ServerPlayer player, string? previousName = null)
        {
            if (server.settings.multifaction && !server.BootstrapMode && !player.IsArbiter && previousName != player.Username &&
                MultiplayerServer.ValidateUsername(previousName) == null)
                server.factions.RenameOnJoin(player, previousName!);
            InitializePlayer(player);
            server.SendNotification("MpPlayerConnected", player.Username);
            server.SendChat($"{player.Username} has joined.");
            server.SendToPlaying(ServerPlayerListPacket.Add(player.PlayerInfoPacket()));
        }

        private void InitializePlayer(ServerPlayer player)
        {
            player.hasJoined = true;
            var standalonePrimaryPlayer = server.IsStandaloneServer &&
                !server.JoinedPlayers.Any(p => p != player && !p.IsArbiter);

            if (server.settings.multifaction && (standalonePrimaryPlayer || player.IsHost) &&
                !server.factions.owners.ContainsKey(server.worldData.hostFactionId) &&
                server.worldData.hostFactionId != server.worldData.spectatorFactionId)
                server.factions.Assign(server.worldData.hostFactionId, new ColonyOwner(player));

            player.FactionId = server.settings.multifaction ? server.factions.Home(player) : server.worldData.hostFactionId;

            if (server.settings.multifaction && !player.IsArbiter && !Players.Any(p => p != player && p.hasJoined && !p.IsArbiter))
                server.commands.Send(CommandType.CancelSessions, ScheduledCommand.NoFaction, ScheduledCommand.Global,
                    ByteWriter.GetBytes(player.FactionId, true));

            if (!player.IsArbiter)
            {
                if (!givenColors.TryGetValue(player.Username, out ColorRGB color))
                    givenColors[player.Username] = color = PlayerColors[givenColors.Count % PlayerColors.Length];
                player.color = color;
            }
        }

        public void SendInitDataCommand(ServerPlayer player)
        {
            server.commands.Send(
                CommandType.InitPlayerData,
                ScheduledCommand.NoFaction, ScheduledCommand.Global,
                ByteWriter.GetBytes(player.id, server.commands.CanUseDevMode(player))
            );
        }

        public void OnServerStop()
        {
            foreach (var player in Players)
                player.conn.Close(MpDisconnectReason.ServerClosed);

            Players.Clear();
        }

        public void MakeHost(ServerPlayer host)
        {
            // The local host skips the loading snapshot, so it must receive every command from the start.
            host.conn.ChangeState(ConnectionStateEnum.ServerPlaying);
            InitializePlayer(host);
            host.SendPlayerList();
            SendInitDataCommand(host);
            host.UpdateStatus(PlayerStatus.Playing);
        }

        public ServerPlayer? GetPlayer(string username)
        {
            return Players.Find(player => player.Username == username);
        }

        public ServerPlayer? GetPlayer(int id)
        {
            return Players.Find(player => player.id == id);
        }
    }
}
