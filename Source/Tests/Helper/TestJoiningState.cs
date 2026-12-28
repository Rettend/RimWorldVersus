using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

public class TestJoiningState(ConnectionBase connection, bool keepAlive, Action receivedWorld) : AsyncConnectionState(connection)
{
    [TypedPacketHandler]
    public void HandleKeepAlive(ServerKeepAlivePacket packet)
    {
        if (keepAlive)
            connection.Send(new ClientKeepAlivePacket(packet.id, 17, false, 0), false);
    }

    [TypedPacketHandler]
    public void HandleTimeControl(ServerTimeControlPacket packet) { }

    private const string RwVersion = "1.0.0";

    protected override async Task RunState()
    {
        connection.Send(ClientProtocolPacket.Current());
        await TypedPacket<ServerProtocolOkPacket>();

        connection.Send(new ClientUsernamePacket(connection.username!));
        await TypedPacket<ServerInitDataRequestPacket>();

        connection.Send(new ClientInitDataPacket
        {
            rwVersion = RwVersion,
            debugOnlySyncCmds = [],
            hostOnlySyncCmds = [],
            modCtorRoundMode = RoundModeEnum.ToNearest,
            staticCtorRoundMode = RoundModeEnum.ToNearest,
            defInfos = [],
            rawMods = []
        });

        var p = await Packet(Packets.Server_UsernameOk);
        p.Seek(p.Length); // Pretend to read to avoid an error about not fully reading a packet

        connection.Send(new ClientJoinDataPacket
        {
            modCtorRoundMode = RoundModeEnum.ToNearest, staticCtorRoundMode = RoundModeEnum.ToNearest, defInfos = []
        });

        await TypedPacket<ServerJoinDataPacket>();

        connection.Send(Packets.Client_WorldRequest);
        p = await Packet(Packets.Server_WorldDataStart);
        p.Seek(p.Length);
        p = await Packet(Packets.Server_WorldData).Fragmented();
        p.Seek(p.Length);

        var list = await TypedPacket<ServerPlayerListPacket>();
        Assert.That(list.action, Is.EqualTo(PlayerListAction.List));
        receivedWorld();
        connection.Close(MpDisconnectReason.Generic);
        connection.ChangeState(ConnectionStateEnum.Disconnected);
    }
}
