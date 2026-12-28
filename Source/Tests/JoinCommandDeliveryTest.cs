using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

[TestFixture]
public class JoinCommandDeliveryTest
{
    MultiplayerServer server = null!;

    [SetUp]
    public void StartServer()
    {
        server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { multifaction = true, direct = false, lan = false });
        server.hostUsername = "host";
        server.worldData.hostFactionId = 10;
        server.worldData.spectatorFactionId = 11;
        server.worldData.savedGame = [];
        server.worldData.sessionData = [];
    }

    [TearDown]
    public void TearDown() => MultiplayerServer.instance = null;

    ServerPlayer MakeHost()
    {
        var host = server.playerManager.OnConnected(new RecordingConnection("host"));
        server.playerManager.MakeHost(host);
        AssertDelivery(host);
        var packets = ((RecordingConnection)host.conn).packets;
        Assert.That(packets.Any(p => p[0] == (byte)Packets.Server_WorldData), Is.False);
        var commands = packets.Where(p => p[0] == (byte)Packets.Server_Command).Select(ReadCommand).ToArray();
        Assert.That(commands[^2].type, Is.EqualTo(CommandType.CancelSessions));
        Assert.That(commands[^2].data, Is.EqualTo(ByteWriter.GetBytes(host.FactionId, true)));
        Assert.That(commands[^1].type, Is.EqualTo(CommandType.InitPlayerData));
        return host;
    }

    [Test]
    public void NewHostReceivesAssignmentAndStartupCommands()
    {
        Assert.That(MakeHost().FactionId, Is.EqualTo(10));
        Assert.That(server.commands.SentCmds, Is.EqualTo(3));
    }

    [Test]
    public void SavedColoniesAndRehostingUseTheCurrentOwnersHome()
    {
        server.factions.owners[10] = new("founder", 0);
        server.factions.owners[12] = new("host", 0);
        server.factions.owners[13] = new("guest", 0);
        Assert.That(MakeHost().FactionId, Is.EqualTo(12));
        var saved = server.factions.owners.ToArray();
        StartServer();
        foreach (var (id, owner) in saved) server.factions.owners[id] = owner;
        Assert.That(MakeHost().FactionId, Is.EqualTo(12));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SnapshotAndLivePacketsCoverJoinTransferAndRejoin(bool waitForJoinPoint)
    {
        var host = MakeHost();
        var guest = server.playerManager.OnConnected(new RecordingConnection("guest"));
        if (waitForJoinPoint) Assert.That(server.worldData.TryStartJoinPointCreation(force: true), Is.True);
        server.playerManager.OnJoin(guest);
        server.playerManager.SendInitDataCommand(guest);
        guest.conn.ChangeState(ConnectionStateEnum.ServerLoading);
        if (waitForJoinPoint)
        {
            Assert.That(guest.IsPlaying, Is.False);
            server.commands.PauseAll();
            server.worldData.EndJoinPointCreation();
        }
        Assert.That(guest.IsPlaying, Is.True);
        AssertDelivery(guest);
        Assert.That(server.factions.Request(host, guest, 10, true), Is.True);
        Assert.That(server.factions.Request(guest, guest, 11, false), Is.True);
        AssertDelivery(guest);
        ((ServerPlayingState)guest.conn.StateObj!).HandleRejoin(new ByteReader([]));
        Assert.That(guest.FactionId, Is.EqualTo(10));
        server.commands.PauseAll();
        Assert.That(((RecordingConnection)guest.conn).packets.Count(p => p[0] == (byte)Packets.Server_WorldData), Is.EqualTo(2));
        AssertDelivery(guest);
        AssertDelivery(host);
    }

    void AssertDelivery(ServerPlayer player)
    {
        var packets = ((RecordingConnection)player.conn).packets;
        int snapshot = packets.FindLastIndex(p => p[0] == (byte)Packets.Server_WorldData);
        int received = 0;
        if (snapshot >= 0)
        {
            var reader = new ByteReader(packets[snapshot]);
            reader.ReadByte();
            reader.ReadInt32();
            reader.ReadInt32();
            received = reader.ReadInt32();
            reader.ReadBool();
            reader.ReadBool();
            reader.ReadPrefixedBytes();
            reader.ReadPrefixedBytes();
            var sequences = new List<int>();
            for (int maps = reader.ReadInt32(); maps > 0; maps--)
            {
                reader.ReadInt32();
                for (int n = reader.ReadInt32(); n > 0; n--)
                    sequences.Add(ScheduledCommand.Deserialize(new ByteReader(reader.ReadPrefixedBytes())).sequence);
            }
            Assert.That(sequences, Is.EquivalentTo(server.worldData.mapCmds.Values.SelectMany(list => list)
                .Select(data => ScheduledCommand.Deserialize(new ByteReader(data)).sequence).Where(seq => seq <= received)));
        }
        foreach (var raw in packets.Skip(snapshot + 1).Where(p => p[0] == (byte)Packets.Server_Command))
            Assert.That(ReadCommand(raw).sequence, Is.EqualTo(++received));
        Assert.That(received, Is.EqualTo(server.commands.SentCmds), player.Username);
    }

    static ServerCommandPacket ReadCommand(byte[] raw)
    {
        var reader = new ByteReader(raw);
        reader.ReadByte();
        var packet = new ServerCommandPacket();
        packet.Bind(new PacketReader(reader));
        return packet;
    }

    sealed class RecordingConnection(string username) : DummyConnection(username)
    {
        internal readonly List<byte[]> packets = new();
        protected override void SendRaw(byte[] raw, bool reliable) => packets.Add(raw);
    }
}
