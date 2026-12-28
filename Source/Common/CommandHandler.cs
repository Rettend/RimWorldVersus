using System;
using System.Linq;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common
{
    public class CommandHandler
    {
        private MultiplayerServer server;

        internal int lastSequence;
        public int SentCmds { get; private set; }

        public CommandHandler(MultiplayerServer server)
        {
            this.server = server;
        }

        public void Send(CommandType cmdType, int factionId, int mapId, byte[] data, ServerPlayer? sourcePlayer = null, ServerPlayer? fauxSource = null)
        {
            if (server.freezeManager.SettingUp && cmdType is CommandType.MapTimeSpeed or CommandType.GlobalTimeSpeed or CommandType.TimeSpeedVote)
                return;

            // policy
            if (sourcePlayer != null)
            {
                if (server.settings.multifaction)
                {
                    if (!server.factions.Controls(sourcePlayer))
                        return;
                    factionId = sourcePlayer.FactionId;
                }
                if (cmdType is CommandType.CreateFaction or CommandType.TransferFaction or CommandType.RenameOwner or
                    CommandType.CancelSessions or CommandType.InitPlayerData or CommandType.CreateJoinPoint)
                    return;
                if (cmdType == CommandType.Sync && data.Length < sizeof(int))
                    return;

                bool debugCmd =
                    cmdType == CommandType.DebugTools ||
                    cmdType == CommandType.Sync && server.InitData!.DebugOnlySyncCmds.Contains(BitConverter.ToInt32(data, 0));
                if (debugCmd && !CanUseDevMode(sourcePlayer))
                    return;

                bool hostOnly = cmdType == CommandType.Sync && server.InitData!.HostOnlySyncCmds.Contains(BitConverter.ToInt32(data, 0));
                if (hostOnly && !sourcePlayer.IsHost)
                    return;

                if (cmdType == CommandType.Sync && server.settings.multifaction)
                {
                    var init = server.InitData!;
                    int id = BitConverter.ToInt32(data, 0);
                    // The per-pawn and separate creation methods are only for old replays.
                    if (id == init.StartingPawn || id == init.MapCreation)
                        return;
                    if (id == init.SharedCreation)
                    {
                        if (!server.factions.Begin(sourcePlayer, mapId, lastSequence + 1, ref data))
                        {
                            sourcePlayer.SendPacket(new ServerNotificationPacket("MpVersusFactionSetupUnavailable"));
                            return;
                        }
                        cmdType = CommandType.CreateFaction;
                    }
                }

                if (cmdType is CommandType.MapTimeSpeed or CommandType.GlobalTimeSpeed &&
                    server.settings.timeControl == TimeControl.HostOnly &&
                    !sourcePlayer.IsHost &&
                    server.PlayingPlayers.Any(p => p.IsHost))
                    return;
            }

            var cmd = new ScheduledCommand(
                cmdType,
                server.gameTimer,
                factionId,
                mapId,
                sourcePlayer?.id ?? fauxSource?.id ?? ScheduledCommand.NoPlayer,
                data, ++lastSequence);
            byte[] toSave = ScheduledCommand.Serialize(cmd);

            // todo cull target players if not global
            server.worldData.mapCmds.GetOrAddNew(mapId).Add(toSave);
            server.worldData.tmpMapCmds?.GetOrAddNew(mapId).Add(toSave);

            if (server.CanUseStandaloneMapStreaming(mapId))
            {
                var serialized = ServerCommandPacket.From(cmd).Serialize();
                foreach (var player in server.PlayingPlayers)
                {
                    if (!player.hasReportedCurrentMap || player.currentMapId < 0 || player.currentMapId == mapId)
                        player.conn.Send(serialized, true);
                }
            }
            else
            {
                server.SendToPlaying(ServerCommandPacket.From(cmd));
            }

            SentCmds++;
        }

        public void AbortLandingIfVacant(int owner, int mapId, byte[] command)
        {
            if (server.IsStandaloneServer || !server.factions.IsVacant(owner)) return;
            Send(CommandType.Sync, owner, mapId, command);
        }

        public void PauseAll()
        {
            if (server.settings.timeControl == TimeControl.LowestWins)
                Send(
                    CommandType.TimeSpeedVote,
                    ScheduledCommand.NoFaction,
                    ScheduledCommand.Global,
                    ByteWriter.GetBytes(TimeVote.ResetGlobal, -1)
                );
            else
                Send(
                    CommandType.PauseAll,
                    ScheduledCommand.NoFaction,
                    ScheduledCommand.Global,
                    Array.Empty<byte>()
                );
        }

        public bool CanUseDevMode(ServerPlayer player) =>
            server.settings.debugMode && server.settings.devModeScope switch
            {
                DevModeScope.Everyone => true,
                DevModeScope.HostOnly => player.IsHost
            };
    }
}
