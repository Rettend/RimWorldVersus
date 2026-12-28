using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

[TestFixture]
public class PlayerNameTest
{
    MultiplayerServer server = null!;
    ServerPlayer host = null!;
    ServerPlayer guest = null!;
    Dictionary<string, ColorRGB> colors = null!;

    [SetUp]
    public void SetUp()
    {
        colors = PlayerManager.givenColors;
        PlayerManager.givenColors = new();
        server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { multifaction = true, direct = false, lan = false });
        server.hostUsername = "Host";
        server.worldData.hostFactionId = 10;
        server.worldData.spectatorFactionId = 11;
        server.worldData.savedGame = [];
        server.worldData.sessionData = [];
        server.factions.owners[12] = new("Guest", 0);
        host = server.playerManager.OnConnected(new Capture("Host"));
        server.playerManager.MakeHost(host);
        guest = Join("Guest");
        Raw(host).Clear();
        Raw(guest).Clear();
    }

    [TearDown]
    public void TearDown()
    {
        MultiplayerServer.instance = null;
        PlayerManager.givenColors = colors;
    }

    ServerPlayer Join(string name, string? previousName = null, ulong steamId = 0, bool arbiter = false)
    {
        var player = server.playerManager.OnConnected(new Capture(""));
        Assert.That(server.playerManager.ReserveName(player, name), Is.Null);
        player.steamId = steamId;
        if (arbiter) player.type = PlayerType.Arbiter;
        server.playerManager.OnJoin(player, previousName);
        player.conn.ChangeState(ConnectionStateEnum.ServerLoading);
        if (player.IsPlaying) player.UpdateStatus(PlayerStatus.Playing);
        return player;
    }

    static void Rename(ServerPlayer player, string name) =>
        ((ServerPlayingState)player.conn.StateObj!).HandleChat(ClientChatPacket.Create("/name " + name));

    [TestCase(true, "NewHost")]
    [TestCase(false, "NewGuest")]
    [TestCase(false, "gUEST")]
    [TestCase(false, "a_1")]
    [TestCase(false, "ABCDEFGHIJKLMNO")]
    public void RenameKeepsAuthorityAndPublishesOnlyTheNameChange(bool isHost, string name)
    {
        var player = isHost ? host : guest;
        var old = player.Username;
        var color = player.color;
        var faction = player.FactionId;
        player.currentMapId = 27;
        var before = server.commands.SentCmds;
        Rename(player, name);

        Assert.That(player.Username, Is.EqualTo(name));
        Assert.That(server.HostPlayer, Is.SameAs(host));
        Assert.That(server.hostUsername, Is.EqualTo(host.Username));
        Assert.That(player.FactionId, Is.EqualTo(faction));
        Assert.That(server.factions.Home(player), Is.EqualTo(faction));
        Assert.That(server.factions.Controls(player), Is.True);
        Assert.That(player.currentMapId, Is.EqualTo(27));
        Assert.That(PlayerManager.givenColors[name], Is.EqualTo(color));
        Assert.That(PlayerManager.givenColors.ContainsKey(old), Is.False);
        Assert.That(server.commands.SentCmds, Is.EqualTo(before + 1));
        foreach (var recipient in new[] { host, guest })
        {
            var command = Read<ServerCommandPacket>(recipient, Packets.Server_Command).Single();
            Assert.That(command.type, Is.EqualTo(CommandType.RenameOwner));
            Assert.That(command.mapId, Is.EqualTo(ScheduledCommand.Global));
            var reader = new ByteReader(command.data);
            Assert.That(reader.ReadInt32(), Is.EqualTo(faction));
            Assert.That(ColonyOwner.Read(reader), Is.EqualTo(new ColonyOwner(player)));
            Assert.That(reader.ReadString(), Is.EqualTo(old));
            var update = Read<ServerPlayerListPacket>(recipient, Packets.Server_PlayerList).Single();
            Assert.That(update.action, Is.EqualTo(PlayerListAction.Rename));
            Assert.That(update.playerId, Is.EqualTo(player.id));
            Assert.That(update.username, Is.EqualTo(name));
            Assert.That(Read<ServerChatPacket>(recipient, Packets.Server_Chat).Single().msg, Is.EqualTo($"{old} is now {name}."));
        }
    }

    [TestCase("hOST")]
    [TestCase("oFfLiNe")]
    [TestCase("ab")]
    [TestCase("ABCDEFGHIJKLMNOP")]
    [TestCase("José")]
    [TestCase("bad-name")]
    [TestCase("two words")]
    public void RefusalIsPrivateAndLeavesTheOriginalOwner(string name)
    {
        server.factions.owners[13] = new("Offline", 981);
        Rename(guest, name);
        Assert.That(guest.Username, Is.EqualTo("Guest"));
        Assert.That(server.factions.Home(guest), Is.EqualTo(12));
        Assert.That(Read<ServerChatPacket>(guest, Packets.Server_Chat).Single().msg, Is.Not.Empty);
        Assert.That(Raw(host), Is.Empty);
    }

    [Test]
    public void ActiveGuestAndConnectingPlayerKeepTheirReservations()
    {
        var joining = server.playerManager.OnConnected(new Capture(""));
        Assert.That(server.playerManager.ReserveName(joining, "Waiting"), Is.Null);
        Rename(host, "guest");
        Rename(host, "WAITING");
        Assert.That(host.Username, Is.EqualTo("Host"));
        Assert.That(server.HostPlayer, Is.SameAs(host));
        Assert.That(joining.Username, Is.EqualTo("Waiting"));
        Assert.That(Raw(guest), Is.Empty);
        Assert.That(Raw(joining), Is.Empty);
        Assert.That(Read<ServerChatPacket>(host, Packets.Server_Chat).Count(), Is.EqualTo(2));
    }

    [Test]
    public void SharedColonyOnlyFollowsTheHost()
    {
        server.settings.multifaction = false;
        guest.FactionId = host.FactionId;
        Rename(guest, "NewGuest");
        Assert.That(Read<ServerCommandPacket>(host, Packets.Server_Command), Is.Empty);
        Rename(host, "NewHost");
        var command = Read<ServerCommandPacket>(guest, Packets.Server_Command).Single();
        Assert.That(command.type, Is.EqualTo(CommandType.RenameOwner));
        Assert.That(new ByteReader(command.data).ReadInt32(), Is.EqualTo(host.FactionId));
        Assert.That(server.HostPlayer, Is.SameAs(host));
    }

    [Test]
    public void APlayerCatchingUpGetsLiveChangesBeforeWorldReady()
    {
        var loading = Join("Loading");
        loading.status = PlayerStatus.Simulating;
        Raw(loading).Clear();
        Rename(guest, "NewGuest");
        Assert.That(Read<ServerCommandPacket>(loading, Packets.Server_Command).Single().type, Is.EqualTo(CommandType.RenameOwner));
        var update = Read<ServerPlayerListPacket>(loading, Packets.Server_PlayerList).Single();
        Assert.That(update.playerId, Is.EqualTo(guest.id));
        Assert.That(update.username, Is.EqualTo("NewGuest"));
        Assert.That(Read<ServerChatPacket>(loading, Packets.Server_Chat).Single().msg, Is.EqualTo("Guest is now NewGuest."));
    }

    [Test]
    public void PendingCreationBlocksRenamingUntilReported()
    {
        var player = Join("Founder");
        Assert.That(server.freezeManager.TryBeginSharedMapSetup(player, ScheduledCommand.Global), Is.True);
        byte[] payload = [];
        Assert.That(server.factions.Begin(player, ScheduledCommand.Global, 99, ref payload), Is.True);
        Rename(player, "Settler");
        Assert.That(player.Username, Is.EqualTo("Founder"));
        server.factions.Complete(host, 99, 14);
        Rename(player, "Settler");
        Assert.That(server.factions.owners[14].Name, Is.EqualTo("Settler"));
    }

    [Test]
    public void OnlyJoinedPlayersCanRenameAndClientsCannotPublishOwnership()
    {
        guest.status = PlayerStatus.Simulating;
        Rename(guest, "Other");
        guest.status = PlayerStatus.Playing;
        guest.hasJoined = false;
        Rename(guest, "Other");
        guest.hasJoined = true;
        guest.type = PlayerType.Arbiter;
        server.HandleChatCommand(guest, "name Other");
        guest.type = PlayerType.Normal;
        server.commands.Send(CommandType.RenameOwner, 10, ScheduledCommand.Global, [], guest);
        Assert.That(guest.Username, Is.EqualTo("Guest"));
        Assert.That(Raw(host), Is.Empty);
    }

    [Test]
    public void RejoinUsesOnlyTheNewNameWithoutSteam()
    {
        server.factions.owners[13] = new("Retired", 0, true);
        Rename(guest, "Retired");
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        Assert.That(Join("Guest").FactionId, Is.EqualTo(11));
        Assert.That(Join("Retired").FactionId, Is.EqualTo(12));
        Assert.That(server.factions.owners[13].Retired, Is.True);
    }

    [Test]
    public void SteamOwnerUpdatesAllMatchingColoniesAndKeepsTheId()
    {
        guest.steamId = 42;
        server.factions.owners[12] = new("Guest", 42);
        server.factions.owners[14] = new("Earlier", 42);
        Rename(guest, "Player_2");
        Assert.That(server.factions.owners[12], Is.EqualTo(new ColonyOwner("Player_2", 42)));
        Assert.That(server.factions.owners[14], Is.EqualTo(server.factions.owners[12]));
        Assert.That(server.factions.Home(new ColonyOwner("Later", 42)), Is.EqualTo(14));
        Assert.That(server.factions.Home(new ColonyOwner("Player_2", 77)), Is.EqualTo(11));
    }

    [Test]
    public void LoadingPlayerGetsRenameInJoinPointCommandsAndCurrentRoster()
    {
        Assert.That(server.worldData.TryStartJoinPointCreation(force: true), Is.True);
        var loading = Join("Loading");
        Assert.That(loading.IsPlaying, Is.False);
        Rename(guest, "After");
        server.worldData.EndJoinPointCreation();
        Assert.That(loading.IsPlaying, Is.True);
        var list = Read<ServerPlayerListPacket>(loading, Packets.Server_PlayerList).Single();
        Assert.That(list.players.Single(p => p.id == guest.id).username, Is.EqualTo("After"));
        Assert.That(Read<ServerChatPacket>(loading, Packets.Server_Chat).Single().msg, Is.EqualTo("Guest is now After."));
        var bytes = server.worldData.mapCmds[ScheduledCommand.Global].Single();
        Assert.That(ScheduledCommand.Deserialize(new ByteReader(bytes)).type, Is.EqualTo(CommandType.RenameOwner));
    }

    [TestCase("Returning", 0UL)]
    [TestCase("hOST", 0UL)]
    [TestCase("Returning", 42UL)]
    public void RehostingUpdatesSavedOwnersBeforeTheFirstSnapshot(string name, ulong steamId)
    {
        server.factions.owners[10] = new("Host", steamId);
        server.factions.owners[13] = new("Host", steamId);
        server.factions.owners[14] = new("Host", steamId, true);
        var returning = new ColonyOwner(name, steamId);
        var saved = new Dictionary<int, ColonyOwner>(server.factions.owners);
        var changes = new List<int>();
        var accepted = FactionOwnership.TryRenameHost(saved, returning, "Host", (id, owner, previous) =>
        {
            Assert.That(previous, Is.EqualTo("Host"));
            changes.Add(id);
            server.factions.owners[id] = owner;
        });
        Assert.That(accepted, Is.True);
        Assert.That(changes, Is.EquivalentTo(new[] { 10, 13 }));
        Assert.That(server.factions.owners[10], Is.EqualTo(returning));
        Assert.That(server.factions.Home(returning), Is.EqualTo(13));
        Assert.That(server.factions.owners[14].Retired, Is.True);
        Assert.That(Raw(guest), Is.Empty);
    }

    [TestCase("Host", "Guest", 0UL, false)]
    [TestCase("Host", "gUEST", 0UL, false)]
    [TestCase("Guest", "Guest", 0UL, true)]
    [TestCase("OtherGame", "Fresh", 0UL, true)]
    [TestCase("OtherGame", "Guest", 0UL, true)]
    [TestCase("OtherGame", "gUEST", 0UL, false)]
    [TestCase("Host", "Fresh", 77UL, true)]
    public void RehostingCannotTakeAnotherColony(string previous, string name, ulong steamId, bool allowed)
    {
        server.factions.owners[10] = new("Host", 42);
        var accepted = FactionOwnership.TryRenameHost(server.factions.owners, new(name, steamId), previous,
            (_, _, _) => Assert.Fail("No owner should change."));
        Assert.That(accepted, Is.EqualTo(allowed));
    }

    [TestCase("Returning")]
    [TestCase("gUEST")]
    public void JoiningUnderANewNameRenamesBeforeAssignmentAndSurvivesJoinPoint(string name)
    {
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        Assert.That(server.worldData.TryStartJoinPointCreation(force: true), Is.True);
        Raw(host).Clear();
        var returning = Join(name, "Guest");
        Assert.That(returning.FactionId, Is.EqualTo(12));
        Assert.That(returning.color, Is.EqualTo(guest.color));
        Assert.That(server.factions.owners[12], Is.EqualTo(new ColonyOwner(name, 0)));
        Assert.That(server.factions.Home(guest), Is.EqualTo(11));
        Assert.That(returning.IsPlaying, Is.False);
        server.worldData.EndJoinPointCreation();
        Assert.That(returning.IsPlaying, Is.True);
        var command = Read<ServerCommandPacket>(host, Packets.Server_Command).Single();
        Assert.That(command.type, Is.EqualTo(CommandType.RenameOwner));
        var stored = ScheduledCommand.Deserialize(new ByteReader(server.worldData.mapCmds[ScheduledCommand.Global].Single()));
        Assert.That(stored.type, Is.EqualTo(command.type));
        Assert.That(stored.data, Is.EqualTo(command.data));
        var data = new ByteReader(stored.data);
        Assert.That(data.ReadInt32(), Is.EqualTo(12));
        Assert.That(ColonyOwner.Read(data), Is.EqualTo(new ColonyOwner(name, 0)));
        Assert.That(data.ReadString(), Is.EqualTo("Guest"));
    }

    [Test]
    public void AnotherInstallCannotRenameTheOnlineOrConnectingOwner()
    {
        Assert.That(Join("Second", "Guest").FactionId, Is.EqualTo(11));
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        var joining = server.playerManager.OnConnected(new Capture(""));
        Assert.That(server.playerManager.ReserveName(joining, "Guest"), Is.Null);
        Assert.That(Join("Third", "Guest").FactionId, Is.EqualTo(11));
        Assert.That(server.factions.owners[12].Name, Is.EqualTo("Guest"));
    }

    [TestCase("Reserved", 13)]
    [TestCase("reserved", 11)]
    public void ExistingDestinationKeepsNormalJoinRules(string name, int expected)
    {
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        server.factions.owners[13] = new("Reserved", 0);
        Assert.That(Join(name, "Guest").FactionId, Is.EqualTo(expected));
        Assert.That(server.factions.owners[12].Name, Is.EqualTo("Guest"));
        Assert.That(server.factions.owners[13].Name, Is.EqualTo("Reserved"));
    }

    [Test]
    public void UnrelatedRetiredAndArbiterNamesCannotMoveAnOfflineColony()
    {
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        server.factions.owners[13] = new("Retired", 0, true);
        Assert.That(Join("Fresh", "AnotherGame").FactionId, Is.EqualTo(11));
        Assert.That(Join("New", "Retired").FactionId, Is.EqualTo(11));
        Assert.That(Join("The Arbiter", "Guest", arbiter: true).FactionId, Is.EqualTo(11));
        Assert.That(server.factions.owners[12].Name, Is.EqualTo("Guest"));
        Assert.That(server.factions.owners[13], Is.EqualTo(new ColonyOwner("Retired", 0, true)));
    }

    [Test]
    public void DifferentSteamIdCannotClaimRememberedNameAndSameIdAlreadyHasAccess()
    {
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        server.factions.owners[12] = new("Guest", 42);
        Assert.That(Join("Other", "Guest", 77).FactionId, Is.EqualTo(11));
        Assert.That(Join("Owner", "Guest", 42).FactionId, Is.EqualTo(12));
        Assert.That(server.factions.owners[12], Is.EqualTo(new ColonyOwner("Guest", 42)));
    }

    [Test]
    public void LostRenameConfirmationDoesNotMoveAnotherColonyOnRetry()
    {
        Rename(guest, "After");
        guest.Disconnect(MpDisconnectReason.ClientLeft);
        server.factions.owners[13] = new("Guest", 0);
        var returning = Join("After", "Guest");
        Assert.That(returning.FactionId, Is.EqualTo(12));
        Assert.That(server.factions.owners[13].Name, Is.EqualTo("Guest"));
    }

    static List<byte[]> Raw(ServerPlayer player) => ((Capture)player.conn).packets;

    static IEnumerable<T> Read<T>(ServerPlayer player, Packets id) where T : struct, IPacket
    {
        foreach (var bytes in Raw(player).Where(b => b[0] == (byte)id))
        {
            var reader = new ByteReader(bytes);
            reader.ReadByte();
            var packet = new T();
            packet.Bind(new PacketReader(reader));
            yield return packet;
        }
    }

    sealed class Capture(string name) : DummyConnection(name)
    {
        internal readonly List<byte[]> packets = new();
        protected override void SendRaw(byte[] raw, bool reliable) => packets.Add(raw);
    }
}
