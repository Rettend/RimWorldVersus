using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

[TestFixture]
public class SharedMapSetupLockTest
{
    MultiplayerServer server = null!;
    ServerPlayer host = null!;
    ServerPlayer spectator = null!;

    [SetUp]
    public void SetUp()
    {
        server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { multifaction = true, direct = false, lan = false });
        server.hostUsername = "host";
        server.worldData.spectatorFactionId = 11;
        server.worldData.mapData[0] = [];
        host = AddPlayer(0, "host", 10);
        spectator = AddPlayer(1, "spectator", 11);
    }

    ServerPlayer AddPlayer(int id, string name, int faction)
    {
        var connection = new RecordingConnection(name);
        var player = new ServerPlayer(id, connection) { FactionId = faction, status = PlayerStatus.Playing };
        connection.serverPlayer = player;
        connection.ChangeState(ConnectionStateEnum.ServerPlaying);
        server.playerManager.Players.Add(player);
        return player;
    }

    [TearDown]
    public void TearDown() => MultiplayerServer.instance = null;

    [Test]
    public void OnlyTheHostCanGiveAwayAnOwnedColony()
    {
        server.factions.owners.Add(10, new ColonyOwner(host));
        var guest = AddPlayer(2, "guest", 11);
        Assert.That(server.factions.Request(spectator, spectator, 10, false), Is.False);
        Assert.That(server.factions.Request(spectator, spectator, 10, true), Is.False);
        Assert.That(server.factions.Request(spectator, host, 11, false), Is.False);
        Assert.That(server.factions.Request(host, guest, 10, true), Is.True);
        Assert.That(host.FactionId, Is.EqualTo(11));
        Assert.That(guest.FactionId, Is.EqualTo(10));
        Assert.That(server.factions.Request(host, host, 10, false), Is.False);
        Assert.That(server.factions.Request(guest, guest, 11, false), Is.True);
        Assert.That(server.factions.Home(guest), Is.EqualTo(10));
        Assert.That(server.factions.Request(guest, guest, 999, false), Is.False);
        var transfer = LastPacket<ServerCommandPacket>(host, Packets.Server_Command);
        Assert.That(transfer.type, Is.EqualTo(CommandType.TransferFaction));
        var data = new ByteReader(transfer.data);
        Assert.That(data.ReadInt32(), Is.EqualTo(10));
        Assert.That(ColonyOwner.Read(data).Name, Is.EqualTo("guest"));
    }

    [Test]
    public void LandingRecoveryRechecksTheColonyBeforeOrderingTheAbort()
    {
        var owner = AddPlayer(2, "pilot", 12);
        owner.hasJoined = true;
        var partner = AddPlayer(3, "partner", 12);
        partner.hasJoined = true;
        byte[] abort = ByteWriter.GetBytes(917);
        int before = server.commands.SentCmds;
        server.commands.AbortLandingIfVacant(12, 0, abort);
        owner.FactionId = 11;
        server.commands.AbortLandingIfVacant(12, 0, abort);
        partner.FactionId = 11;
        owner.FactionId = 12;
        server.commands.AbortLandingIfVacant(12, 0, abort);
        Assert.That(server.commands.SentCmds, Is.EqualTo(before));
        owner.FactionId = 11;
        server.commands.AbortLandingIfVacant(12, 0, abort);
        var cmd = ScheduledCommand.Deserialize(new ByteReader(server.worldData.mapCmds[0].Single()));
        Assert.That(cmd.type, Is.EqualTo(CommandType.Sync));
        Assert.That(cmd.factionId, Is.EqualTo(12));
        Assert.That(cmd.playerId, Is.EqualTo(ScheduledCommand.NoPlayer));
        Assert.That(cmd.data, Is.EqualTo(abort));
    }
    [Test]
    public void OnlyTheLastDepartureCancelsAndClientsCannotForgeCleanup()
    {
        host.hasJoined = spectator.hasJoined = true;
        server.factions.owners.Add(10, new ColonyOwner(host));
        var partner = AddPlayer(2, "partner", 10);
        partner.hasJoined = true;
        int Cancellations() => server.worldData.mapCmds.Values.SelectMany(list => list)
            .Count(bytes => ScheduledCommand.Deserialize(new ByteReader(bytes)).type == CommandType.CancelSessions);
        server.commands.Send(CommandType.CancelSessions, 10, -1, ByteWriter.GetBytes(10, false), host);
        server.playerManager.SetDisconnected(partner.conn, MpDisconnectReason.ClientLeft);
        Assert.That(Cancellations(), Is.Zero);
        server.playerManager.SetDisconnected(host.conn, MpDisconnectReason.ClientLeft);
        Assert.That(Cancellations(), Is.EqualTo(1));
    }

    [Test]
    public void FirstJoinRecoversAbandonedDialogsAndSwitchingAwayReleasesTheLastColony()
    {
        server.factions.owners.Add(10, new ColonyOwner(host));
        server.worldData.hostFactionId = 10;
        server.playerManager.OnJoin(host);
        var startup = LastPacket<ServerCommandPacket>(host, Packets.Server_Command);
        Assert.That(startup.type, Is.EqualTo(CommandType.CancelSessions));
        Assert.That(startup.data, Is.EqualTo(ByteWriter.GetBytes(10, true)));
        Assert.That(server.factions.Request(host, host, 11, false), Is.True);
        var leaving = LastPacket<ServerCommandPacket>(host, Packets.Server_Command);
        Assert.That(leaving.type, Is.EqualTo(CommandType.CancelSessions));
        Assert.That(leaving.data, Is.EqualTo(ByteWriter.GetBytes(10, false)));
    }
    [Test]
    public void CommandsUseTheCurrentServerAssignmentEvenAfterTransfer()
    {
        server.factions.owners.Add(10, new ColonyOwner(host));
        void SendAs(ServerPlayer player, int claimedFaction) =>
            server.commands.Send(CommandType.Designator, claimedFaction, 0, [1], player);
        int LastFaction() => LastPacket<ServerCommandPacket>(host, Packets.Server_Command).factionId;

        SendAs(host, 99);
        Assert.That(LastFaction(), Is.EqualTo(10));
        SendAs(spectator, 10);
        Assert.That(LastFaction(), Is.EqualTo(11));
        Assert.That(server.factions.Request(host, spectator, 10, true), Is.True);
        SendAs(spectator, 11);
        Assert.That(LastFaction(), Is.EqualTo(10));
        int count = server.commands.SentCmds;
        host.FactionId = 10;
        SendAs(host, 10);
        Assert.That(server.commands.SentCmds, Is.EqualTo(count));
        server.commands.Send(CommandType.TimeSpeedVote, -1, -1, [], fauxSource: host);
        Assert.That(LastFaction(), Is.EqualTo(ScheduledCommand.NoFaction));
    }

    [Test]
    public void RestartRetiresTheOldAssignmentOnlyOnSuccess()
    {
        server.StartInitData().SetResult(new ServerInitData([], false, "test", [], [], default, [], 41, 42, 43));
        server.factions.owners[8] = new ColonyOwner(spectator);
        server.factions.owners[10] = new ColonyOwner(host);
        spectator.hasJoined = true;
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        void Submit(int result)
        {
            server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), spectator);
            var cmd = LastPacket<ServerCommandPacket>(host, Packets.Server_Command);
            Assert.That(cmd.factionId, Is.EqualTo(11));
            Assert.That(server.factions.Request(host, host, 8, true), Is.False);
            server.factions.Complete(host, cmd.sequence, result);
        }
        Submit(-1);
        Assert.That(server.factions.Home(spectator), Is.EqualTo(8));
        Submit(12);
        Assert.That(server.factions.Home(spectator), Is.EqualTo(12));
        Assert.That(server.factions.Request(spectator, spectator, 8, false), Is.False);
        Assert.That(server.factions.Request(host, host, 8, true), Is.False);
        Assert.That(server.factions.Home(host), Is.EqualTo(10));
    }

    [Test]
    public void CreationRequiresLockAndSurvivesDisconnectBeforeHostConfirmation()
    {
        server.StartInitData().SetResult(new ServerInitData([], false, "test", [], [], default, [], 41, 42, 43));
        spectator.steamId = 123;
        void Submit() => server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), spectator);
        Submit();
        server.commands.Send(CommandType.CreateFaction, 11, 0, [], spectator);
        server.commands.Send(CommandType.TransferFaction, 11, -1, [], spectator);
        Assert.That(server.commands.SentCmds, Is.Zero);
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), host);
        server.commands.Send(CommandType.Sync, 11, -1, ByteWriter.GetBytes(42), spectator);
        Assert.That(server.commands.SentCmds, Is.Zero);
        Submit();
        Submit();
        Assert.That(server.commands.SentCmds, Is.EqualTo(1));
        var creation = LastPacket<ServerCommandPacket>(host, Packets.Server_Command);
        Assert.That(creation.type, Is.EqualTo(CommandType.CreateFaction));
        var reader = new ByteReader(creation.data);
        Assert.That(ColonyOwner.Read(reader), Is.EqualTo(new ColonyOwner(spectator)));
        Assert.That(reader.ReadInt32(), Is.EqualTo(41));
        server.factions.Complete(spectator, creation.sequence, 99);
        Assert.That(server.factions.owners, Is.Empty);
        spectator.Disconnect(MpDisconnectReason.NetFailed);
        server.factions.Complete(host, creation.sequence, 12);
        var replacement = AddPlayer(2, "renamed", 11);
        replacement.steamId = 123;
        server.playerManager.OnJoin(replacement);
        Assert.That(replacement.FactionId, Is.EqualTo(12));
        var different = AddPlayer(3, "spectator", 11);
        different.steamId = 456;
        Assert.That(server.factions.Home(different), Is.EqualTo(11));
    }

    [Test]
    public void StandaloneRestartRespectsTransfersAfterCreation()
    {
        server.IsStandaloneServer = true;
        server.factions.owners[8] = new ColonyOwner(spectator);
        var creation = new ByteWriter();
        new ColonyOwner(spectator).Write(creation);
        server.factions.RestoreCommand(new ScheduledCommand(CommandType.CreateFaction, 0, 11, 0, 1, creation.ToArray(), 1));
        void Transfer(int id, ServerPlayer player, int sequence)
        {
            var data = new ByteWriter();
            data.WriteInt32(id);
            new ColonyOwner(player).Write(data);
            server.factions.RestoreCommand(new ScheduledCommand(CommandType.TransferFaction, 0, -1, -1, -1, data.ToArray(), sequence));
        }
        Transfer(12, host, 2);
        Transfer(10, spectator, 3);
        server.factions.Complete(host, 1, 12);
        Assert.That(server.factions.owners[8].Retired, Is.True);
        Assert.That(server.factions.Home(host), Is.EqualTo(12));
        Assert.That(server.factions.Home(spectator), Is.EqualTo(10));
    }

    [Test]
    public void StandaloneUsesTheFirstPlayingClientForCreationResults()
    {
        server.IsStandaloneServer = true;
        server.hostUsername = null;
        server.StartInitData().SetResult(new ServerInitData([], false, "test", [], [], default, [], 41, 42, 43));
        spectator.hasJoined = true;
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), spectator);
        var seq = LastPacket<ServerCommandPacket>(host, Packets.Server_Command).sequence;
        server.factions.Complete(spectator, seq, 10);
        Assert.That(spectator.FactionId, Is.EqualTo(11));
        server.factions.Complete(host, seq, 12);
        Assert.That(spectator.FactionId, Is.EqualTo(12));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void StandaloneAcceptsAnotherReportWhenFirstDisconnects(bool early)
    {
        server.IsStandaloneServer = true;
        server.hostUsername = null;
        server.StartInitData().SetResult(new ServerInitData([], false, "test", [], [], default, [], 41, 42, 43));
        spectator.hasJoined = true;
        var other = AddPlayer(2, "other", 11);
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), spectator);
        var seq = LastPacket<ServerCommandPacket>(host, Packets.Server_Command).sequence;
        if (early) server.factions.Complete(other, seq, 12);
        Assert.That(spectator.FactionId, Is.EqualTo(11));
        server.playerManager.SetDisconnected(host.conn, MpDisconnectReason.ClientLeft);
        if (!early) server.factions.Complete(other, seq, 12);
        Assert.That(spectator.FactionId, Is.EqualTo(12));
        server.factions.Complete(spectator, seq, 13);
        Assert.That(server.factions.owners.ContainsKey(13), Is.False);
    }

    [Test]
    public void NewMapRequiresOneAuthorizedDraftAndRejectsLegacyPawnUploads()
    {
        server.StartInitData().SetResult(new ServerInitData([], false, "test", [], [], default, [], 41, 42, 43));
        server.freezeManager.TryBeginSharedMapSetup(spectator, ScheduledCommand.Global);
        server.commands.Send(CommandType.Sync, 11, -1, ByteWriter.GetBytes(43), spectator);
        server.commands.Send(CommandType.Sync, 11, -1, ByteWriter.GetBytes(42), spectator);
        server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), spectator);
        Assert.That(server.commands.SentCmds, Is.Zero);
        server.commands.Send(CommandType.Sync, 11, -1, ByteWriter.GetBytes(41), spectator);
        Assert.That(LastPacket<ServerCommandPacket>(host, Packets.Server_Command).type, Is.EqualTo(CommandType.CreateFaction));
    }

    [Test]
    public void FailedSetupCanBeRetriedAndAssignsTheConnectedOwner()
    {
        server.StartInitData().SetResult(new ServerInitData([], false, "test", [], [], default, [], 41, 42, 43));
        spectator.hasJoined = true;
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            server.commands.Send(CommandType.Sync, 11, 0, ByteWriter.GetBytes(41), spectator);
            var creation = LastPacket<ServerCommandPacket>(host, Packets.Server_Command);
            server.factions.Complete(host, creation.sequence, attempt == 0 ? -1 : 12);
        }
        Assert.That(spectator.FactionId, Is.EqualTo(12));
        Assert.That(server.freezeManager.Frozen, Is.False);
        Assert.That(server.factions.Home(spectator), Is.EqualTo(12));
    }

    [Test]
    public void ReconnectReplacesSilentPlayerEvenAtCapacity()
    {
        server.settings.maxPlayers = 2;
        var replacement = AddPlayer(2, "incoming", 11);
        var manager = server.playerManager;
        Assert.That(manager.ReserveName(replacement, "spectator"), Is.EqualTo(MpDisconnectReason.UsernameAlreadyOnline));
        spectator.lastReceivedAt = -7 * MultiplayerServer.NetTicksPerSecond;
        Assert.That(manager.ReserveName(replacement, "spectator"), Is.Null);
        Assert.That(server.GetPlayer("spectator"), Is.SameAs(replacement));
        Assert.That(spectator.conn.State, Is.EqualTo(ConnectionStateEnum.Disconnected));
    }

    [Test]
    public void ReconnectHonorsSteamIdentityAndProtectsHost()
    {
        var replacement = AddPlayer(2, "incoming", 11);
        spectator.steamId = 123;
        replacement.steamId = 456;
        spectator.lastReceivedAt = -30 * MultiplayerServer.NetTicksPerSecond;
        var manager = server.playerManager;
        Assert.That(manager.ReserveName(replacement, "spectator"), Is.EqualTo(MpDisconnectReason.UsernameAlreadyOnline));
        replacement.steamId = spectator.steamId;
        Assert.That(manager.ReserveName(replacement, "spectator"), Is.Null);
        host.lastReceivedAt = spectator.lastReceivedAt;
        Assert.That(manager.ReserveName(replacement, "host"), Is.EqualTo(MpDisconnectReason.UsernameAlreadyOnline));
    }

    [Test]
    public void LoadMergesReplayAndIncomingCommandsInServerOrder()
    {
        server.commands.Send(CommandType.Designator, 10, 0, [1]);
        server.commands.Send(CommandType.GlobalTimeSpeed, 10, ScheduledCommand.Global, [2]);
        var streams = server.worldData.mapCmds.ToDictionary(pair => pair.Key,
            pair => ScheduledCommand.DeserializeCmds(ScheduledCommand.SerializeCmds(
                pair.Value.Select(bytes => ScheduledCommand.Deserialize(new ByteReader(bytes))).ToList())));
        server.commands.Send(CommandType.Designator, 10, 0, [3]);
        streams[0].Add(LastPacket<ServerCommandPacket>(host, Packets.Server_Command).ToCommand());
        Assert.That(ScheduledCommand.Merge(streams).Select(cmd => cmd.data.Single()), Is.EqualTo(new byte[] { 1, 2, 3 }));
        var old = ScheduledCommand.Serialize(streams[0][0]);
        Assert.That(ScheduledCommand.Deserialize(new ByteReader(old[..^4])).sequence, Is.Zero);
    }

    [Test]
    public void NonhostSpectatorHoldsPauseDespiteHostUnfreeze()
    {
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0), Is.True);
        host.frozen = false;
        server.freezeManager.Tick();
        Assert.That(server.freezeManager.Frozen, Is.True);
        server.freezeManager.EndSharedMapSetup(spectator, 0);
        Assert.That(server.freezeManager.Frozen, Is.False);
    }

    [Test]
    public void OtherPlayerCannotReleaseOwnersLock()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        server.freezeManager.EndSharedMapSetup(host, 0);
        server.freezeManager.EndSharedMapSetup(spectator, 99);
        Assert.That(server.freezeManager.Frozen, Is.True);
    }

    [Test]
    public void SetupBlocksSpeedAndJoinPointsUntilRelease()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        foreach (var type in new[] { CommandType.MapTimeSpeed, CommandType.GlobalTimeSpeed, CommandType.TimeSpeedVote })
            server.commands.Send(type, 10, 0, [1], host);
        host.ResetTimeVotes();
        Assert.That(server.worldData.TryStartJoinPointCreation(force: true), Is.False);
        Assert.That(server.worldData.WaitJoinPoint().IsCompleted, Is.True);
        Assert.That(server.commands.SentCmds, Is.Zero);
        server.freezeManager.EndSharedMapSetup(spectator, 0);
        Assert.That(server.commands.SentCmds, Is.EqualTo(1));
        Assert.That(server.worldData.TryStartJoinPointCreation(force: true), Is.True);
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0), Is.False);
    }

    [Test]
    public void OnlyHostCanCancelAndLateRenewalCannotReacquire()
    {
        var freeze = server.freezeManager;
        freeze.TryBeginSharedMapSetup(spectator, 0, 3);
        Assert.That(LastPacket<ServerFreezePacket>(host, Packets.Server_Freeze).setupOwner, Is.EqualTo(spectator.id));
        freeze.CancelSetup(spectator, spectator.id, 3);
        freeze.CancelSetup(host, spectator.id, 2);
        Assert.That(freeze.Frozen, Is.True);
        freeze.CancelSetup(host, spectator.id, 3);
        ((ServerPlayingState)spectator.conn.StateObj!).HandleSharedMapSetup(new(true, 0, 3, renew: true));
        Assert.That(freeze.Frozen, Is.False);
        Assert.That(LastPacket<ServerFreezePacket>(host, Packets.Server_Freeze).setupOwner, Is.EqualTo(-1));
    }

    [Test]
    public void SetupLeaseRenewsOnServerTimeAndExpiresEvenWhenFrozen()
    {
        var timer = typeof(MultiplayerServer).GetProperty(nameof(server.NetTimer))!;
        var freeze = server.freezeManager;
        freeze.TryBeginSharedMapSetup(spectator, 0, 3);
        timer.SetValue(server, FreezeManager.LeaseTicks - 1);
        ((ServerPlayingState)spectator.conn.StateObj!).HandleSharedMapSetup(new(true, 0, 3, renew: true));
        timer.SetValue(server, FreezeManager.LeaseTicks + 1);
        freeze.Tick();
        Assert.That(freeze.Frozen, Is.True);
        timer.SetValue(server, 2 * FreezeManager.LeaseTicks);
        freeze.Tick();
        Assert.That(freeze.Frozen, Is.False);
        freeze.TryBeginSharedMapSetup(spectator, 0);
        spectator.FactionId = 10;
        freeze.Tick();
        Assert.That(freeze.Frozen, Is.False);
    }

    [Test]
    public void SecondSetupIsRejected()
    {
        var another = AddPlayer(2, "another", 11);
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0), Is.True);
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(another, 0), Is.False);
    }

    [Test]
    public void LateReleaseCannotEndNewRequest()
    {
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0, 1), Is.True);
        server.freezeManager.EndSharedMapSetup(spectator, 0, 1);
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0, 2), Is.True);
        server.freezeManager.EndSharedMapSetup(spectator, 0, 1);
        Assert.That(server.freezeManager.Frozen, Is.True);
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0, 3), Is.False);
        server.freezeManager.EndSharedMapSetup(spectator, 0, 2);
        Assert.That(server.freezeManager.Frozen, Is.False);
    }

    [Test]
    public void OwnerDisconnectReleasesLock()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        server.playerManager.Players.Remove(spectator);
        server.freezeManager.Tick();
        Assert.That(server.freezeManager.Frozen, Is.False);
    }

    [TestCase(PlayerStatus.Desynced)]
    [TestCase(PlayerStatus.Simulating)]
    public void OwnerLeavingPlayingStateReleasesLock(PlayerStatus status)
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        spectator.status = status;
        server.freezeManager.Tick();
        Assert.That(server.freezeManager.Frozen, Is.False);
    }

    [Test]
    public void OnlyPlayingSpectatorOnKnownMapCanBegin()
    {
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(host, 0), Is.False);
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 99), Is.False);
        spectator.status = PlayerStatus.Desynced;
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(spectator, 0), Is.False);
        Assert.That(server.freezeManager.Frozen, Is.False);
    }

    [Test]
    public void OrdinaryNonhostFreezeStillDoesNotFreezeServer()
    {
        spectator.frozen = true;
        server.freezeManager.Tick();
        Assert.That(server.freezeManager.Frozen, Is.False);
    }

    [Test]
    public void EndingSetupPreservesIndependentHostFreeze()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        host.frozen = true;
        server.freezeManager.EndSharedMapSetup(spectator, 0);
        Assert.That(server.freezeManager.Frozen, Is.True);
        AssertFreezeOnBothClients(frozen: true, waiting: true);
    }

    [Test]
    public void SetupHoldBroadcastsNonblockingFreezeToBothClients()
    {
        server.gameTimer = 575;
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);

        Assert.That(server.freezeManager.Frozen, Is.True);
        Assert.That(server.freezeManager.WaitingForPlayers, Is.False);
        AssertFreezeOnBothClients(frozen: true, waiting: false);
        Assert.That(LastPacket<ServerFreezePacket>(host, Packets.Server_Freeze).gameTimer, Is.EqualTo(575));
        Assert.That(LastPacket<ServerFreezePacket>(spectator, Packets.Server_Freeze).gameTimer, Is.EqualTo(575));
    }

    [Test]
    public void SetupAcknowledgementDoesNotRestoreWaitingModal()
    {
        var state = (ServerPlayingState)spectator.conn.StateObj!;
        state.HandleSharedMapSetup(new ClientSharedMapSetupPacket(true, 0, 7));
        // A retry sends the owner another freeze packet without a broadcast.
        state.HandleSharedMapSetup(new ClientSharedMapSetupPacket(true, 0, 7));

        AssertFreezeOnBothClients(frozen: true, waiting: false);
        var acknowledgement = LastPacket<ServerSharedMapSetupPacket>(spectator, Packets.Server_SharedMapSetup);
        Assert.That(acknowledgement.granted, Is.True);
        Assert.That(acknowledgement.requestId, Is.EqualTo(7));
    }

    [Test]
    public void NativeWaitStartingAndEndingDuringSetupBroadcastsReasonChanges()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        host.frozen = true;
        server.freezeManager.Tick();
        AssertFreezeOnBothClients(frozen: true, waiting: true);

        host.frozen = false;
        server.freezeManager.Tick();
        Assert.That(server.freezeManager.Frozen, Is.True);
        AssertFreezeOnBothClients(frozen: true, waiting: false);
        foreach (var player in new[] { host, spectator })
            Assert.That(((RecordingConnection)player.conn).packets.Count(p => p[0] == (byte)Packets.Server_Freeze), Is.EqualTo(3));
    }

    [Test]
    public void UnknownMapWaitsForJoinPoint()
    {
        var state = (ServerPlayingState)spectator.conn.StateObj!;
        state.HandleSharedMapSetup(new(true, 23, 8));
        var packet = LastPacket<ServerSharedMapSetupPacket>(spectator, Packets.Server_SharedMapSetup);
        Assert.That(packet.unknownMap && !packet.granted, Is.True);
        server.worldData.mapData[23] = [];
        state.HandleSharedMapSetup(new(true, 23, 9));
        packet = LastPacket<ServerSharedMapSetupPacket>(spectator, Packets.Server_SharedMapSetup);
        Assert.That(packet.granted && !packet.unknownMap && server.freezeManager.Frozen, Is.True);
    }

    [Test]
    public void SetupStartingDuringNativeWaitDoesNotHideIt()
    {
        host.frozen = true;
        server.freezeManager.Tick();
        ((ServerPlayingState)spectator.conn.StateObj!).HandleSharedMapSetup(new ClientSharedMapSetupPacket(true, 0));

        Assert.That(server.freezeManager.WaitingForPlayers, Is.True);
        AssertFreezeOnBothClients(frozen: true, waiting: true);
    }

    [Test]
    public void NativeWaitRetainsOtherPlayersLoadingGraceDuringSetup()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        host.frozen = true;
        server.freezeManager.Tick();
        host.frozen = false;
        spectator.frozen = true;
        server.freezeManager.Tick();
        AssertFreezeOnBothClients(frozen: true, waiting: true);

        spectator.frozen = false;
        server.freezeManager.Tick();
        AssertFreezeOnBothClients(frozen: true, waiting: false);
    }

    [Test]
    public void SetupEndingWithoutNativeWaitDoesNotInventOne()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        spectator.frozen = true;
        server.freezeManager.EndSharedMapSetup(spectator, 0);

        Assert.That(server.freezeManager.Frozen, Is.False);
        Assert.That(server.freezeManager.WaitingForPlayers, Is.False);
        AssertFreezeOnBothClients(frozen: false, waiting: false);
    }

    [Test]
    public void OwnerDisconnectDoesNotClearIndependentNativeWait()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        host.frozen = true;
        server.freezeManager.Tick();
        server.playerManager.Players.Remove(spectator);
        server.freezeManager.Tick();

        Assert.That(server.freezeManager.Frozen, Is.True);
        Assert.That(server.freezeManager.WaitingForPlayers, Is.True);
    }

    [Test]
    public void HostDisconnectClearsNativeWaitButNotOwnersSetupHold()
    {
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        host.frozen = true;
        server.freezeManager.Tick();
        server.playerManager.Players.Remove(host);
        server.freezeManager.Tick();

        Assert.That(server.freezeManager.Frozen, Is.True);
        Assert.That(server.freezeManager.WaitingForPlayers, Is.False);
        Assert.That(LastPacket<ServerFreezePacket>(spectator, Packets.Server_Freeze).waitingForPlayers, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void JoiningClientReceivesSetupAndNativeWaitState(bool nativeWait)
    {
        server.worldData.savedGame = [];
        server.worldData.sessionData = [];
        server.freezeManager.TryBeginSharedMapSetup(spectator, 0);
        host.frozen = nativeWait;
        server.freezeManager.Tick();
        new ServerLoadingState(spectator.conn).SendWorldData();

        var raw = ((RecordingConnection)spectator.conn).packets.Single(p => p[0] == (byte)Packets.Server_WorldData);
        var reader = new ByteReader(raw);
        reader.ReadByte();
        Assert.That(reader.ReadInt32(), Is.EqualTo(spectator.FactionId));
        Assert.That(reader.ReadInt32(), Is.EqualTo(server.gameTimer));
        Assert.That(reader.ReadInt32(), Is.EqualTo(server.commands.SentCmds));
        Assert.That(reader.ReadBool(), Is.True);
        Assert.That(reader.ReadBool(), Is.EqualTo(nativeWait));
        Assert.That(reader.ReadPrefixedBytes(), Is.Empty);
        Assert.That(reader.ReadPrefixedBytes(), Is.Empty);
    }

    void AssertFreezeOnBothClients(bool frozen, bool waiting)
    {
        foreach (var player in new[] { host, spectator })
        {
            var packet = LastPacket<ServerFreezePacket>(player, Packets.Server_Freeze);
            Assert.That(packet.frozen, Is.EqualTo(frozen), player.Username);
            Assert.That(packet.waitingForPlayers, Is.EqualTo(waiting), player.Username);
        }
    }

    [Test]
    public void ChatAndPingAudienceIncludesSenderAndSelectedFactionsOnly()
    {
        var ally = AddPlayer(2, "ally", 12);
        var state = (ServerPlayingState)host.conn.StateObj!;
        state.HandleChat(ClientChatPacket.Create("help") with { factions = [12] });
        state.HandlePing(new(0, -1, -1, 5, 6) { factions = [12] });
        foreach (var player in new[] { host, ally })
        {
            var chat = LastPacket<ServerChatPacket>(player, Packets.Server_Chat);
            Assert.That(chat.playerId, Is.EqualTo(host.id));
            Assert.That(chat.allies, Is.True);
            Assert.That(LastPacket<ServerPingLocPacket>(player, Packets.Server_PingLocation).data.x, Is.EqualTo(5));
        }
        var packets = ((RecordingConnection)spectator.conn).packets;
        Assert.That(packets, Is.Empty);
        state.HandleChat(ClientChatPacket.Create("everyone"));
        state.HandlePing(new(-1, 2, 0, 0, 0));
        Assert.That(packets, Has.Count.EqualTo(2));
    }

    static T LastPacket<T>(ServerPlayer player, Packets id) where T : struct, IPacket
    {
        var raw = ((RecordingConnection)player.conn).packets.Last(p => p[0] == (byte)id);
        var reader = new ByteReader(raw);
        reader.ReadByte();
        var packet = new T();
        packet.Bind(new PacketReader(reader));
        return packet;
    }

    sealed class RecordingConnection(string username) : DummyConnection(username)
    {
        internal readonly List<byte[]> packets = new();
        protected override void SendRaw(byte[] raw, bool reliable) => packets.Add(raw);
    }
}
