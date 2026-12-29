using LiteNetLib;
using Multiplayer.Common;

namespace Tests;

[NonParallelizable]
public class ServerTest
{
    private List<Action> teardownActions = new();

    private (bool detail, bool verbose, Action<string>? error) previousLog;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        previousLog = (ServerLog.detailEnabled, ServerLog.verboseEnabled, ServerLog.error);
        ServerLog.detailEnabled = true;
        ServerLog.verboseEnabled = true;
        ServerLog.error = Assert.Fail;
    }

    [OneTimeTearDown]
    public void RestoreLogging() =>
        (ServerLog.detailEnabled, ServerLog.verboseEnabled, ServerLog.error) = previousLog;

    [TearDown]
    public void TearDown()
    {
        foreach (var action in teardownActions)
            action();
        teardownActions.Clear();
    }

    [Test]
    public void Test()
    {
        var server = MakeServer(out var port);
        ConnectClient(server, port);
        Assert.That(server.InitDataState, Is.EqualTo(InitDataState.Complete));
    }

    [Test]
    public async Task JoinPointAbortUnblocksWaiters()
    {
        var server = new MultiplayerServer(new ServerSettings
        {
            gameName = "Test",
            direct = false,
            lan = false
        });

        Assert.That(server.worldData.TryStartJoinPointCreation(true), Is.True);
        Assert.That(server.worldData.CreatingJoinPoint, Is.True);

        var waitTask = server.worldData.WaitJoinPoint();
        Assert.That(waitTask.IsCompleted, Is.False);

        server.worldData.AbortJoinPointCreation();

        Assert.That(waitTask.IsCompleted, Is.True);
        var completed = await waitTask;

        Assert.That(completed, Is.SameAs(server.worldData));
        Assert.That(server.worldData.CreatingJoinPoint, Is.False);
        Assert.That(server.worldData.WaitJoinPoint().IsCompleted, Is.True);
    }

    [Test]
    public void LoadingStateHandlesKeepAliveWhileWaitingForJoinPoint()
    {
        var server = MakeServer(out var port, s => Assert.That(s.worldData.TryStartJoinPointCreation(true), Is.True));

        ConnectClient(server, port, keepAlive: true);
        Assert.That(server.worldData.CreatingJoinPoint, Is.False);
    }

    [Test]
    public void StandaloneJoinWithExistingPlayer_DoesNotStartJoinPoint()
    {
        var server = MakeServer(out var port, s =>
        {
            s.IsStandaloneServer = true;
            s.settings.autoJoinPoint = AutoJoinPointFlags.Join;
            var existing = new RecordingConnection("existing");
            existing.ChangeState(ConnectionStateEnum.ServerPlaying);
            s.playerManager.OnConnected(existing);
        });

        ConnectClient(server, port);
        Assert.That(server.worldData.CreatingJoinPoint, Is.False);
    }

    private static void ConnectClient(MultiplayerServer server, int port, bool keepAlive = false)
    {
        var listener = new TestNetListener(keepAlive);
        var client = new NetManager(listener);
        Assert.That(client.Start(), Is.True);
        try
        {
            var peer = client.Connect("127.0.0.1", port, "");
            var disconnected = new TaskCompletionSource();
            string progress = "Waiting for the server loop";
            bool received = false;

            void CheckServer()
            {
                var player = server.GetPlayer("test1");
                if (keepAlive && player is { ticksBehind: 17 } && server.worldData.CreatingJoinPoint)
                    server.worldData.EndJoinPointCreation();
                Volatile.Write(ref progress, $"tick={server.NetTimer}, state={player?.conn.State}, " +
                    $"keepAlive={player?.keepAliveAt}, joinPoint={server.worldData.CreatingJoinPoint}");
                if (Volatile.Read(ref received) && player == null)
                    disconnected.TrySetResult();
                else
                    server.Enqueue(CheckServer);
            }

            // Only one check per server tick, even when the client polls much faster.
            server.Enqueue(CheckServer);
            bool finished = SpinWait.SpinUntil(() =>
            {
                client.PollEvents();
                if (listener.ReceivedWorld) Volatile.Write(ref received, true);
                return disconnected.Task.IsCompleted;
            }, TimeSpan.FromSeconds(5));
            Assert.That(finished, Is.True, $"Client must receive the world and disconnect. " +
                $"Client={peer.ConnectionState}, world={received}; server: {Volatile.Read(ref progress)}.");
        }
        finally { client.Stop(); }
    }

    private MultiplayerServer MakeServer(out int port, Action<MultiplayerServer>? configure = null)
    {
        var server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings
        {
            gameName = "Test",
            direct = true,
            directAddress = "127.0.0.1:0", // 0 makes the OS choose any free port
            lan = false,
            autoJoinPoint = 0 // Disable: test server has no game simulation to complete join points
        })
        {
            running = true
        };

        server.worldData.savedGame = Array.Empty<byte>();
        configure?.Invoke(server);

        var badEndpoint = server.settings.TryParseEndpoints(out var endpoints);
        Assert.That(badEndpoint, Is.Null);
        var success = LiteNetManager.Create(server, endpoints, out var liteNet);
        Assert.That(success, Is.True);
        server.netManagers.Add(liteNet);

        port = liteNet.netManagers[0].manager.LocalPort;

        var serverThread = new Thread(server.Run) { IsBackground = true };
        // Register the loop thread so TryStop's join contract is exercised here too.
        server.serverThread = serverThread;
        serverThread.Start();

        teardownActions.Add(() =>
        {
            server.running = false;
            Assert.That(serverThread.Join(timeout: TimeSpan.FromSeconds(2)), Is.True, "Server thread did not stop.");
        });

        return server;
    }
}
