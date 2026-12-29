using System;
using System.Collections.Generic;
using System.IO;
using Multiplayer.Common;

namespace Tests;

[TestFixture]
public class StandalonePersistenceTest
{
    private string tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"mp-standalone-persistence-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        MultiplayerServer.instance = null;

        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, true);
    }

    [Test]
    public void WriteJoinPoint_PersistsCommandsAndTickForReload()
    {
        var server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings())
        {
            IsStandaloneServer = true,
            persistence = new StandalonePersistence(tempDir),
        };

        server.worldData.savedGame = [1, 2, 3];
        server.worldData.sessionData = [4, 5, 6];
        server.worldData.mapData[7] = [7, 8, 9];

        var worldCmd = ScheduledCommand.Serialize(new ScheduledCommand(CommandType.Sync, 1234, 1, ScheduledCommand.Global, 5, [10]));
        var mapCmd = ScheduledCommand.Serialize(new ScheduledCommand(CommandType.Designator, 1234, 1, 7, 5, [11]));
        server.worldData.mapCmds[ScheduledCommand.Global] = [worldCmd];
        server.worldData.mapCmds[7] = [mapCmd];

        server.persistence.WriteJoinPoint(server.worldData, 1234);

        var reloadedServer = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings())
        {
            IsStandaloneServer = true,
            persistence = new StandalonePersistence(tempDir),
        };

        var info = reloadedServer.persistence.LoadInto(reloadedServer);

        Assert.That(info?.protocol, Is.EqualTo(MpVersion.Protocol));
        Assert.That(reloadedServer.gameTimer, Is.EqualTo(1234));
        Assert.That(reloadedServer.startingTimer, Is.EqualTo(1234));
        Assert.That(reloadedServer.worldData.savedGame, Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(reloadedServer.worldData.sessionData, Is.EqualTo(new byte[] { 4, 5, 6 }));
        Assert.That(reloadedServer.worldData.mapData[7], Is.EqualTo(new byte[] { 7, 8, 9 }));
        Assert.That(reloadedServer.worldData.mapCmds[ScheduledCommand.Global], Has.Count.EqualTo(1));
        Assert.That(reloadedServer.worldData.mapCmds[7], Has.Count.EqualTo(1));

        var reloadedWorldCmd = ScheduledCommand.Deserialize(new ByteReader(reloadedServer.worldData.mapCmds[ScheduledCommand.Global][0]));
        var reloadedMapCmd = ScheduledCommand.Deserialize(new ByteReader(reloadedServer.worldData.mapCmds[7][0]));

        Assert.That(reloadedWorldCmd.ticks, Is.EqualTo(1234));
        Assert.That(reloadedMapCmd.ticks, Is.EqualTo(1234));
        Assert.That(reloadedServer.worldData.standaloneWorldSnapshot.tick, Is.EqualTo(1234));
        Assert.That(reloadedServer.worldData.standaloneMapSnapshots[7].tick, Is.EqualTo(1234));
    }

    [TestCase(17009)]
    [TestCase(17010)]
    public void RestoresRenameAfterTheLastWorldSnapshot(int protocol)
    {
        var persistence = new StandalonePersistence(tempDir);
        var server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { multifaction = true })
        {
            IsStandaloneServer = true
        };
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Compress, true))
            gzip.Write("<savegame><versusColonyOwners><li><factionId>10</factionId><name>Before</name></li></versusColonyOwners></savegame>"u8);
        server.worldData.savedGame = buffer.ToArray();
        persistence.EnsureDirectories();
        var infoPath = Path.Combine(persistence.SavedDir, "info.xml");
        File.WriteAllBytes(infoPath, ReplayInfo.Write(new ReplayInfo { protocol = protocol, name = "Legacy" }));
        var owner = new ColonyOwner("Before", 0);
        server.factions.owners[10] = owner;
        server.worldData.hostFactionId = 10;
        server.worldData.spectatorFactionId = 11;
        var returning = server.playerManager.OnConnected(new DummyConnection("After"));
        server.playerManager.OnJoin(returning, "Before");
        Assert.That(returning.FactionId, Is.EqualTo(10));
        persistence.WriteJoinPoint(server.worldData, 10);
        var loaded = MultiplayerServer.instance = new MultiplayerServer(server.settings) { IsStandaloneServer = true };
        var info = persistence.LoadInto(loaded);
        Assert.That(info?.protocol, Is.EqualTo(MpVersion.Protocol));
        Assert.That(info?.name, Is.EqualTo("Legacy"));
        Assert.That(loaded.factions.Home(new ColonyOwner("After", 0)), Is.EqualTo(10));
        Assert.That(loaded.factions.Home(owner), Is.EqualTo(loaded.worldData.spectatorFactionId));
    }

    [Test]
    public void RestoresSavedOwnersAndLaterTransfersBeforeFirstConnection()
    {
        var persistence = new StandalonePersistence(tempDir);
        var server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings { multifaction = true })
        {
            IsStandaloneServer = true,
        };
        using var buffer = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Compress, true))
            gzip.Write("""
                <savegame><game><world><components>
                  <li><versusColonyOwners>
                    <li><factionId>10</factionId><name>original</name><steamId>5678</steamId></li>
                    <li><factionId>9</factionId><name>guest</name><retired>True</retired></li>
                  </versusColonyOwners></li>
                  <li><sharedMapFactionStarts>
                    <li><factionId>9</factionId><creatorName>guest</creatorName></li>
                    <li><factionId>10</factionId><creatorName>old name</creatorName></li>
                    <li><factionId>12</factionId><creatorName>guest</creatorName></li>
                  </sharedMapFactionStarts></li>
                </components></world></game></savegame>
                """u8);
        server.worldData.savedGame = buffer.ToArray();
        var data = new ByteWriter();
        data.WriteInt32(12);
        new ColonyOwner("new name", 0).Write(data);
        server.commands.Send(CommandType.TransferFaction, -1, -1, data.ToArray());
        persistence.WriteJoinPoint(server.worldData, 10);
        var loaded = MultiplayerServer.instance = new MultiplayerServer(server.settings) { IsStandaloneServer = true };
        persistence.LoadInto(loaded);
        Assert.That(loaded.factions.owners[9].Retired, Is.True);
        Assert.That(loaded.factions.Home(new ColonyOwner("renamed", 5678)), Is.EqualTo(10));
        Assert.That(loaded.factions.Home(new ColonyOwner("new name", 0)), Is.EqualTo(12));
        Assert.That(loaded.factions.Home(new ColonyOwner("guest", 0)), Is.EqualTo(loaded.worldData.spectatorFactionId));
        loaded.commands.Send(CommandType.PauseAll, -1, -1, []);
        Assert.That(ScheduledCommand.Deserialize(new ByteReader(loaded.worldData.mapCmds[-1].Last())).sequence, Is.EqualTo(2));
    }

    [TestCase(17002)]
    [TestCase(0)]
    [TestCase(18000)]
    public void IncompatibleSaveCannotReplaceOrLoadState(int protocol)
    {
        var persistence = new StandalonePersistence(tempDir);
        persistence.EnsureDirectories();
        var world = Path.Combine(persistence.SavedDir, "world.dat");
        File.WriteAllBytes(world, [42]);
        var file = Path.Combine(tempDir, "save.zip");
        var info = ReplayInfo.Write(new ReplayInfo { protocol = protocol });
        using (var zip = System.IO.Compression.ZipFile.Open(file, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var entry = zip.CreateEntry("world/000_save").Open()) entry.WriteByte(7);
            using (var entry = zip.CreateEntry("info").Open()) entry.Write(info);
        }
        Assert.Throws<InvalidDataException>(() => persistence.SeedFromSaveZip(file));
        Assert.That(File.ReadAllBytes(world), Is.EqualTo(new byte[] { 42 }));
        var server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings());
        server.worldData.savedGame = [99];
        File.WriteAllBytes(Path.Combine(persistence.SavedDir, "info.xml"), info);
        Assert.Throws<InvalidDataException>(() => persistence.LoadInto(server));
        Assert.That(server.worldData.savedGame, Is.EqualTo(new byte[] { 99 }));
    }

    [Test]
    public void LoadInto_FallsBackToLatestReplaySectionTick()
    {
        var persistence = new StandalonePersistence(tempDir);
        persistence.EnsureDirectories();

        File.WriteAllBytes(Path.Combine(tempDir, "Saved", "world.dat"), [1]);
        File.WriteAllBytes(Path.Combine(tempDir, "Saved", "session.dat"), []);
        File.WriteAllBytes(Path.Combine(tempDir, "Saved", "world_cmds.dat"), ScheduledCommand.SerializeCmds(new List<ScheduledCommand>()));
        File.WriteAllBytes(Path.Combine(tempDir, "Saved", "info.xml"), ReplayInfo.Write(new ReplayInfo
        {
            protocol = MpVersion.Protocol,
            sections = new List<ReplaySection>
            {
                new(100, 100),
                new(999, 999),
            }
        }));

        var server = MultiplayerServer.instance = new MultiplayerServer(new ServerSettings())
        {
            IsStandaloneServer = true,
            persistence = persistence,
        };

        persistence.LoadInto(server);

        Assert.That(server.gameTimer, Is.EqualTo(999));
        Assert.That(server.startingTimer, Is.EqualTo(999));
    }
}