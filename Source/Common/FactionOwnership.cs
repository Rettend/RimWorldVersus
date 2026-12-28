using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Xml;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common;

public readonly record struct ColonyOwner(string Name, ulong SteamId, bool Retired = false)
{
    public ColonyOwner(ServerPlayer player) : this(player.Username, player.steamId) { }

    public bool Matches(ColonyOwner other) => !Retired && !other.Retired && (SteamId != 0 && other.SteamId != 0
        ? SteamId == other.SteamId
        : !string.IsNullOrEmpty(Name) && Name == other.Name);

    public void Write(ByteWriter writer)
    {
        writer.WriteString(Name);
        writer.WriteULong(SteamId);
    }

    public static ColonyOwner Read(ByteReader data) => new(data.ReadString(), data.ReadULong());
}

public class FactionOwnership(MultiplayerServer server)
{
    public readonly SortedDictionary<int, ColonyOwner> owners = new();
    readonly Dictionary<int, ColonyOwner> pending = new();
    readonly Dictionary<int, int> restoredTransfers = new();
    readonly Dictionary<int, ServerPlayer> reporters = new();
    readonly Dictionary<(int sequence, ServerPlayer player), int> backups = new();
    private int Spectator => server.worldData.spectatorFactionId;

    public int Home(ServerPlayer player) => Home(new ColonyOwner(player));

    public int Home(ColonyOwner owner)
    {
        return owners.Reverse().Where(pair => pair.Value.Matches(owner))
            .Select(pair => pair.Key).DefaultIfEmpty(Spectator).First();
    }

    internal bool Controls(ServerPlayer player) => player.FactionId == Spectator ||
        owners.TryGetValue(player.FactionId, out var owner) && owner.Matches(new ColonyOwner(player));

    internal void RestoreStandalone(byte[] save)
    {
        using var gzip = new GZipStream(new MemoryStream(save), CompressionMode.Decompress);
        using var reader = XmlReader.Create(gzip);
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Name is not ("versusColonyOwners" or "sharedMapFactionStarts"))
                continue;
            bool legacy = reader.Name == "sharedMapFactionStarts";
            using var subtree = reader.ReadSubtree();
            var doc = new XmlDocument();
            doc.Load(subtree);
            foreach (XmlNode entry in doc.DocumentElement!.ChildNodes)
            {
                if (!int.TryParse(entry["factionId"]?.InnerText, out int id) || legacy && owners.ContainsKey(id))
                    continue;
                ulong.TryParse(entry["steamId"]?.InnerText, out var steam);
                bool.TryParse(entry["retired"]?.InnerText, out var retired);
                owners[id] = new ColonyOwner(entry[legacy ? "creatorName" : "name"]?.InnerText ?? "", steam, retired);
            }
        }
    }

    internal void RestoreCommand(ScheduledCommand cmd)
    {
        var reader = new ByteReader(cmd.data);
        if (cmd.type == CommandType.CreateFaction)
            pending[cmd.sequence] = ColonyOwner.Read(reader);
        else if (cmd.type is CommandType.TransferFaction or CommandType.RenameOwner)
        {
            int id = reader.ReadInt32();
            owners[id] = ColonyOwner.Read(reader);
            restoredTransfers[id] = cmd.sequence;
        }
    }

    internal bool Creating(ColonyOwner owner) => pending.Values.Any(owner.Matches);

    internal bool Reserved(string name, ColonyOwner player) =>
        owners.Values.Concat(pending.Values).Any(o => !o.Retired && !o.Matches(player) && PlayerManager.SameName(o.Name, name));

    public static bool TryRenameHost(IReadOnlyDictionary<int, ColonyOwner> saved, ColonyOwner host,
        string previousName, System.Action<int, ColonyOwner, string> rename)
    {
        if (previousName == host.Name) return true;
        var previous = host with { Name = previousName };
        bool ownsColony = saved.Values.Any(o => o.Matches(previous));
        if (saved.Values.Any(o => !o.Retired && PlayerManager.SameName(o.Name, host.Name) && !o.Matches(previous) &&
                (ownsColony || !o.Matches(host))))
            return false;

        foreach (var (id, owner) in saved)
            if (owner.Name == previousName && owner.Matches(previous))
                rename(id, owner with { Name = host.Name }, previousName);
        return true;
    }

    internal void RenameOnJoin(ServerPlayer player, string previousName)
    {
        var previous = new ColonyOwner(previousName, player.steamId);
        if (Home(player) != Spectator || Reserved(player.Username, previous) || Creating(previous))
            return;

        var owned = owners.Values.Where(o => o.Matches(previous)).ToArray();
        if (!owned.Any(o => o.Name == previousName)) return;
        if (server.playerManager.Players.Any(p => p != player &&
            (PlayerManager.SameName(p.Username, previousName) || owned.Any(o => o.Matches(new ColonyOwner(p))))))
            return;

        Rename(previous, player.Username, false);
        if (PlayerManager.givenColors.Remove(previousName, out var color))
            PlayerManager.givenColors[player.Username] = color;
    }

    internal void Rename(ColonyOwner previous, string name, bool host)
    {
        if (!server.settings.multifaction)
        {
            if (host) Publish(server.worldData.hostFactionId, previous with { Name = name }, previous.Name);
            return;
        }

        var owned = owners.Where(pair => pair.Value.Matches(previous)).ToArray();
        foreach (var (id, owner) in owned)
            owners[id] = owner with { Name = name };
        foreach (var (id, owner) in owned)
            Publish(id, owners[id], owner.Name);
    }

    internal void Assign(int factionId, ColonyOwner target)
    {
        owners[factionId] = target;
        Publish(factionId, target);
    }

    void Publish(int factionId, ColonyOwner target, string? previousName = null)
    {
        var writer = new ByteWriter();
        writer.WriteInt32(factionId);
        target.Write(writer);
        if (previousName != null) writer.WriteString(previousName);
        server.commands.Send(previousName == null ? CommandType.TransferFaction : CommandType.RenameOwner,
            ScheduledCommand.NoFaction, ScheduledCommand.Global, writer.ToArray());
    }

    internal bool Begin(ServerPlayer player, int mapId, int sequence, ref byte[] data)
    {
        if (!server.freezeManager.HoldsSetup(player, mapId) || data.Length > 64000)
            return false;

        var owner = new ColonyOwner(player);
        if (Creating(owner))
            return false;
        var writer = new ByteWriter();
        owner.Write(writer);
        writer.WriteRaw(data);
        data = writer.ToArray();
        pending.Add(sequence, owner);
        if (server.IsStandaloneServer && server.PlayingPlayers.FirstOrDefault() is { } first)
            reporters[sequence] = first;
        return true;
    }

    internal bool IsVacant(int id) => server.settings.multifaction && id != Spectator &&
        !server.playerManager.Players.Any(p => p.hasJoined && !p.IsArbiter && p.FactionId == id);

    internal void CancelIfVacant(int id)
    {
        if (!IsVacant(id)) return;
        server.commands.Send(CommandType.CancelSessions, ScheduledCommand.NoFaction, ScheduledCommand.Global,
            ByteWriter.GetBytes(id, false));
    }

    internal void Disconnected(ServerPlayer player)
    {
        foreach (var key in backups.Keys.Where(k => k.player == player).ToArray())
            backups.Remove(key);
        foreach (int sequence in reporters.Where(p => p.Value == player).Select(p => p.Key).ToArray())
        {
            reporters.Remove(sequence);
            foreach (var other in server.PlayingPlayers)
                if (backups.TryGetValue((sequence, other), out var result))
                {
                    Complete(other, sequence, result);
                    break;
                }
        }
    }

    public void Complete(ServerPlayer reporter, int sequence, int factionId)
    {
        if (!pending.TryGetValue(sequence, out var owner) || !server.PlayingPlayers.Contains(reporter) ||
            !server.IsStandaloneServer && !reporter.IsHost)
            return;
        if (reporters.TryGetValue(sequence, out var first) && first != reporter && server.PlayingPlayers.Contains(first))
        {
            backups.TryAdd((sequence, reporter), factionId);
            return;
        }
        pending.Remove(sequence);
        reporters.Remove(sequence);
        foreach (var key in backups.Keys.Where(k => k.sequence == sequence).ToArray())
            backups.Remove(key);
        // Standalone loads transfers before the first client replays and confirms earlier creations.
        bool TransferredLater(int id) => restoredTransfers.TryGetValue(id, out int transfer) && transfer > sequence;
        if (factionId < 0 || factionId == Spectator || owners.ContainsKey(factionId) && !TransferredLater(factionId))
            return;

        foreach (var old in owners.Where(pair => pair.Value.Matches(owner) && !TransferredLater(pair.Key)).ToArray())
        {
            owners[old.Key] = old.Value with { Retired = true };
            foreach (var occupant in server.playerManager.Players.Where(p => p.FactionId == old.Key))
                Switch(occupant, Spectator, false);
            CancelIfVacant(old.Key);
        }
        if (TransferredLater(factionId)) return;
        owners.Add(factionId, owner);
        var player = server.playerManager.Players.FirstOrDefault(p => p.hasJoined && owner.Matches(new ColonyOwner(p)));
        if (player != null)
            Switch(player, factionId);
    }

    public bool Request(ServerPlayer sender, ServerPlayer player, int factionId, bool transfer)
    {
        if (sender != player && !sender.IsHost || !player.IsPlaying || player.IsArbiter)
            return false;

        if (server.settings.multifaction && factionId != Spectator)
        {
            if (!owners.TryGetValue(factionId, out var current) || current.Retired)
                return false;
            var target = new ColonyOwner(player);
            if (transfer && sender.IsHost)
            {
                if (pending.Values.Any(p => p.Matches(current) || p.Matches(target)))
                    return false;
                Assign(factionId, target);
                foreach (var other in server.playerManager.Players.Where(p => p != player && p.FactionId == factionId))
                    Switch(other, Spectator, false);
            }
            else if (!current.Matches(target))
                return false;
        }
        Switch(player, factionId);
        return true;
    }

    void Switch(ServerPlayer player, int factionId, bool cancel = true)
    {
        if (player.FactionId == factionId)
            return;
        int previous = player.FactionId;
        player.FactionId = factionId;
        if (cancel && player.hasJoined) CancelIfVacant(previous);
        server.freezeManager.Tick();
        server.SendToPlaying(new ServerSetFactionPacket(player.id, factionId));
    }
}
