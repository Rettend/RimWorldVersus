using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common;

public class ServerJoiningState : AsyncConnectionState
{
    public ServerJoiningState(ConnectionBase connection) : base(connection)
    {
    }

    protected override async Task RunState()
    {
        HandleProtocol(await TypedPacket<ClientProtocolPacket>());
        if (!alive) return;
        var identity = await TypedPacket<ClientUsernamePacket>();
        HandleUsername(identity);
        if (!alive) return;

        while (alive && Server.InitData == null)
        {
            if (Server.InitDataState == InitDataState.Requested)
            {
                await Server.InitDataTask();
                continue;
            }

            var request = Server.StartInitData();
            ServerInitData? data = null;
            try
            {
                Player.SendPacket(new ServerInitDataRequestPacket(Server.settings.syncConfigs));
                if (await TypedPacketOrNull<ClientInitDataPacket>() is { } packet)
                    data = ServerInitData.FromNet(packet);
            }
            finally
            {
                // A failed read or conversion must let another connected player supply the data.
                request.SetResult(data);
            }
        }
        if (!alive) return;

        connection.Send(Packets.Server_UsernameOk);

        if (!HandleClientJoinData(await TypedPacket<ClientJoinDataPacket>()) || !alive)
            return;

        if (Server.settings.pauseOnJoin)
            Server.commands.PauseAll();

        if (!Server.IsStandaloneServer && Server.settings.autoJoinPoint.HasFlag(AutoJoinPointFlags.Join))
            Server.worldData.TryStartJoinPointCreation(sourcePlayer: Player);

        Server.playerManager.OnJoin(Player, identity.previousName);
        Server.playerManager.SendInitDataCommand(Player);

        await Packet(Packets.Client_WorldRequest);

        connection.ChangeState(ConnectionStateEnum.ServerLoading);
    }

    private void HandleProtocol(ClientProtocolPacket packet)
    {
        if (packet.protocolVersion != MpVersion.Protocol)
            Player.Disconnect(MpDisconnectReason.Protocol, ByteWriter.GetBytes(MpVersion.Version, MpVersion.Protocol));
        else
        {
            Player.SendPacket(new ServerProtocolOkPacket(Server.settings.hasPassword, Server.IsStandaloneServer)
            {
                autosaveInterval = Server.settings.autosaveInterval,
                autosaveUnit = Server.settings.autosaveUnit
            });

            if (Server.BootstrapMode)
            {
                var settingsMissing = !File.Exists(Path.Combine(AppContext.BaseDirectory, "settings.toml"));
                var saveMissing = !File.Exists(Path.Combine(AppContext.BaseDirectory, "save.zip"));
                connection.Send(new ServerBootstrapPacket(true, settingsMissing, saveMissing));
            }
        }
    }

    private void HandleUsername(ClientUsernamePacket packet)
    {
        if (Server.settings.hasPassword)
        {
            string? password = packet.password;
            if (password != Server.settings.password)
            {
                Player.Disconnect(MpDisconnectReason.BadGamePassword);
                return;
            }
        }

        string username = packet.username;

        if (MultiplayerServer.ValidateUsername(username, Player.IsArbiter) is { } error)
        {
            Player.Disconnect(error);
            return;
        }

        if (Server.playerManager.ReserveName(Player, username) is { } reason)
            Player.Disconnect(reason);
    }

    private bool HandleClientJoinData(ClientJoinDataPacket packet)
    {
        var serverInitData = Server.InitData ??
                             throw new Exception("Server init data is null during handling of client join data");
        if ((packet.modCtorRoundMode, packet.staticCtorRoundMode) != serverInitData.RoundModes)
        {
            Player.Disconnect($"FP round modes don't match: {(packet.modCtorRoundMode, packet.staticCtorRoundMode)} != {serverInitData.RoundModes}");
            return false;
        }

        var defStatus = new DefCheckStatus[packet.defInfos.Length];
        var defsMatch = true;

        for (var i = 0; i < packet.defInfos.Length; i++)
        {
            var status = DefCheckStatus.Ok;

            var defInfo = packet.defInfos[i];
            if (!serverInitData.DefInfos.TryGetValue(defInfo.name, out DefInfo info))
                status = DefCheckStatus.Not_Found;
            else if (info.count != defInfo.count)
                status = DefCheckStatus.Count_Diff;
            else if (info.hash != defInfo.hash)
                status = DefCheckStatus.Hash_Diff;

            if (status != DefCheckStatus.Ok)
                defsMatch = false;

            defStatus[i] = status;
        }

        connection.SendFragmented(new ServerJoinDataPacket
        {
            gameName = Server.settings.gameName,
            playerId = Player.id,
            rwVersion = serverInitData.RwVersion,
            mpVersion = MpVersion.Version,
            defStatus = defStatus,
            configsIncluded = serverInitData.IncludeConfigs,
            rawServerInitData = serverInitData.RawData,
        }.Serialize());

        if (Server.BootstrapMode)
        {
            connection.ChangeState(ConnectionStateEnum.ServerBootstrap);
        }

        return defsMatch;
    }
}

public enum DefCheckStatus : byte
{
    Ok,
    Not_Found,
    Count_Diff,
    Hash_Diff,
}
