using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

[NonParallelizable]
public class JoinThreadTest
{
    private MultiplayerServer server = null!;
    private MultiplayerServer? previous;

    private sealed class Peer() : RecordingConnection("")
    {
        public readonly List<int> threads = [];
        public MpDisconnectReason? closed;
        public Action<Packets>? sent;

        protected override void SendRaw(byte[] raw, bool reliable)
        {
            threads.Add(Environment.CurrentManagedThreadId);
            base.SendRaw(raw, reliable);
            sent?.Invoke(SentPackets[^1]);
        }

        protected override void OnClose(ServerDisconnectPacket? goodbye) => closed = goodbye?.reason;

        public void Deliver<T>(T packet) where T : struct, IPacket
        {
            var bytes = packet.Serialize();
            HandleReceiveRaw(new ByteReader([(byte)bytes.id, .. bytes.data]), true);
        }

        public void RequestWorld()
        {
            Deliver(new ClientJoinDataPacket { defInfos = [] });
            HandleReceiveRaw(new ByteReader([(byte)Packets.Client_WorldRequest]), true);
        }
    }

    [SetUp]
    public void SetUp()
    {
        previous = MultiplayerServer.instance;
        server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings
        {
            gameName = "Test", direct = false, lan = false, autoJoinPoint = 0, pauseOnJoin = false
        });
        server.worldData.savedGame = [];
        server.worldData.sessionData = [];
    }

    [TearDown]
    public void TearDown() => MultiplayerServer.instance = previous;

    private Peer Connect()
    {
        var peer = new Peer { username = null };
        peer.ChangeState(ConnectionStateEnum.ServerJoining);
        server.playerManager.OnConnected(peer);
        return peer;
    }

    private Peer Identify(string name)
    {
        var peer = Connect();
        peer.Deliver(ClientProtocolPacket.Current());
        bool acknowledged = peer.SentPackets is [Packets.Server_ProtocolOk];
        peer.Deliver(new ClientUsernamePacket(name));
        Assert.That(acknowledged, Is.True);
        return peer;
    }

    private static ClientInitDataPacket Init() => new()
    {
        rwVersion = "1.0", debugOnlySyncCmds = [], hostOnlySyncCmds = [], defInfos = [], rawMods = []
    };

    [Test]
    public void ImmediateUsernameAfterProtocolOkRunsOnDeliveryThread()
    {
        var thread = Environment.CurrentManagedThreadId;
        for (int i = 0; i < 64; i++)
        {
            var peer = Identify("player");
            Assert.That(peer.SentPackets[^1], Is.EqualTo(Packets.Server_InitDataRequest));
            Assert.That(peer.threads, Is.All.EqualTo(thread));
            peer.serverPlayer!.Disconnect(MpDisconnectReason.ClientLeft);
            Assert.That(server.InitDataState, Is.EqualTo(InitDataState.Waiting));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ConcurrentJoinsResumeAllLiveWaitersInline(bool abort)
    {
        var thread = Environment.CurrentManagedThreadId;
        var provider = Identify("provider");
        var peers = Enumerable.Range(1, 4).Select(i => Identify($"player{i}")).ToArray();
        peers[0].serverPlayer!.Disconnect(MpDisconnectReason.ClientLeft);
        provider.serverPlayer!.Disconnect(MpDisconnectReason.ClientLeft);
        Assert.That(peers[0].SentPackets.Count, Is.EqualTo(1));
        var replacement = peers.Single(p => p.SentPackets.Contains(Packets.Server_InitDataRequest));
        replacement.Deliver(Init());
        Assert.That(server.worldData.TryStartJoinPointCreation(true), Is.True);
        foreach (var peer in peers.Skip(1))
        {
            Assert.That(peer.SentPackets[^1], Is.EqualTo(Packets.Server_UsernameOk));
            peer.RequestWorld();
            Assert.That(peer.State, Is.EqualTo(ConnectionStateEnum.ServerLoading));
        }

        peers[1].serverPlayer!.Disconnect(MpDisconnectReason.ClientLeft);
        if (abort) server.worldData.AbortJoinPointCreation();
        else server.worldData.EndJoinPointCreation();
        Assert.That(peers[1].SentPackets, Does.Not.Contain(Packets.Server_WorldDataStart));
        foreach (var peer in peers.Skip(2))
        {
            Assert.That(peer.State, Is.EqualTo(ConnectionStateEnum.ServerPlaying));
            Assert.That(peer.SentPackets, Does.Contain(Packets.Server_WorldData));
            Assert.That(peer.threads, Is.All.EqualTo(thread));
        }
    }

    [Test]
    public void LastPlayerDisconnectAbortsJoinPointWithoutSendingWorld()
    {
        var peer = Identify("player");
        peer.Deliver(Init());
        Assert.That(server.worldData.TryStartJoinPointCreation(true), Is.True);
        peer.RequestWorld();
        peer.serverPlayer!.Disconnect(MpDisconnectReason.ClientLeft);
        Assert.That(server.worldData.CreatingJoinPoint, Is.False);
        Assert.That(peer.SentPackets, Does.Not.Contain(Packets.Server_WorldDataStart));
        Assert.That(peer.State, Is.EqualTo(ConnectionStateEnum.Disconnected));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void NextJoinPointCanStartWhilePreviousWaitersResume(bool abort)
    {
        var peer = Identify("player");
        peer.Deliver(Init());
        Assert.That(server.worldData.TryStartJoinPointCreation(true), Is.True);
        peer.RequestWorld();
        peer.sent = id =>
        {
            if (id == Packets.Server_WorldDataStart)
                server.worldData.TryStartJoinPointCreation(true);
        };
        if (abort) server.worldData.AbortJoinPointCreation();
        else server.worldData.EndJoinPointCreation();
        Assert.That(peer.State, Is.EqualTo(ConnectionStateEnum.ServerPlaying));
        Assert.That(server.worldData.CreatingJoinPoint, Is.True);
        Assert.That(server.worldData.WaitJoinPoint().IsCompleted, Is.False);
        server.worldData.AbortJoinPointCreation();
    }

    [Test]
    public void RejectedProtocolAndDisconnectedPacketWaitEndTheState()
    {
        var rejected = Connect();
        var before = (ServerJoiningState)rejected.StateObj!;
        rejected.Deliver(new ClientProtocolPacket(-1));
        Assert.That(rejected.closed, Is.EqualTo(MpDisconnectReason.Protocol));
        Assert.That(before.CurrentTask!.IsCompletedSuccessfully, Is.True);
        var waiting = Connect();
        var state = (ServerJoiningState)waiting.StateObj!;
        waiting.Deliver(ClientProtocolPacket.Current());
        waiting.serverPlayer!.Disconnect(MpDisconnectReason.ClientLeft);
        Assert.That(state.CurrentTask!.IsCompletedSuccessfully, Is.True);
        Assert.That(waiting.closed, Is.EqualTo(MpDisconnectReason.ClientLeft));
        Assert.That(server.playerManager.Players, Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void InvalidInitDataReleasesWaitersAndDisconnectsProvider(bool truncated)
    {
        var provider = Identify("provider");
        var next = Identify("next");
        var invalid = Init();
        invalid.defInfos = [new() { name = "duplicate" }, new() { name = "duplicate" }];
        var error = ServerLog.error;
        var errors = new List<string>();
        try
        {
            ServerLog.error = errors.Add;
            if (truncated) provider.HandleReceiveRaw(new ByteReader([(byte)Packets.Client_InitData]), true);
            else provider.Deliver(invalid);
        }
        finally { ServerLog.error = error; }

        Assert.That(errors.Any(e => e.Contains("Exception in state ServerJoiningState")), Is.True);
        Assert.That(provider.closed, Is.EqualTo(MpDisconnectReason.StateException));
        Assert.That(next.SentPackets[^1], Is.EqualTo(Packets.Server_InitDataRequest));
        next.Deliver(Init());
        Assert.That(next.SentPackets[^1], Is.EqualTo(Packets.Server_UsernameOk));
    }
}
