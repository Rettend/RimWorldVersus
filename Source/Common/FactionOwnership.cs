using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Xml;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common;

public readonly record struct ColonyOwner(string Name, ulong SteamId)
{
    public ColonyOwner(ServerPlayer player) : this(player.Username, player.steamId) { }

    public bool Matches(ColonyOwner other) => SteamId != 0 && other.SteamId != 0
        ? SteamId == other.SteamId
        : Name.Length > 0 && Name == other.Name;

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
    private int Spectator => server.worldData.spectatorFactionId;

    public int Home(ServerPlayer player) => Home(new ColonyOwner(player));

    public int Home(ColonyOwner owner)
    {
        return owners.Reverse().Where(pair => pair.Value.Matches(owner))
            .Select(pair => pair.Key).DefaultIfEmpty(Spectator).First();
    }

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
                owners[id] = new ColonyOwner(entry[legacy ? "creatorName" : "name"]?.InnerText ?? "", steam);
            }
        }
    }

    internal void RestoreCommand(ScheduledCommand cmd)
    {
        var reader = new ByteReader(cmd.data);
        if (cmd.type == CommandType.CreateFaction)
            pending[cmd.sequence] = ColonyOwner.Read(reader);
        else if (cmd.type == CommandType.TransferFaction)
            owners[reader.ReadInt32()] = ColonyOwner.Read(reader);
    }

    internal void Assign(int factionId, ColonyOwner target)
    {
        owners[factionId] = target;
        var writer = new ByteWriter();
        writer.WriteInt32(factionId);
        target.Write(writer);
        server.commands.Send(CommandType.TransferFaction, ScheduledCommand.NoFaction, ScheduledCommand.Global, writer.ToArray());
    }

    internal bool Begin(ServerPlayer player, int mapId, int sequence, ref byte[] data)
    {
        if (!server.freezeManager.HoldsSetup(player, mapId) || data.Length > 64000)
            return false;

        var owner = new ColonyOwner(player);
        if (pending.Values.Any(owner.Matches))
            return false;
        var writer = new ByteWriter();
        owner.Write(writer);
        writer.WriteRaw(data);
        data = writer.ToArray();
        pending.Add(sequence, owner);
        return true;
    }

    public void Complete(ServerPlayer reporter, int sequence, int factionId)
    {
        var authority = server.IsStandaloneServer ? server.PlayingPlayers.FirstOrDefault() : server.PlayingPlayers.FirstOrDefault(p => p.IsHost);
        if (reporter != authority || !pending.TryGetValue(sequence, out var owner))
            return;
        pending.Remove(sequence);
        if (factionId < 0 || factionId == Spectator || owners.ContainsKey(factionId))
            return;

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
            if (!owners.TryGetValue(factionId, out var current))
                return false;
            var target = new ColonyOwner(player);
            if (transfer && sender.IsHost)
            {
                Assign(factionId, target);
                foreach (var other in server.playerManager.Players.Where(p => p != player && p.FactionId == factionId))
                    Switch(other, Spectator);
            }
            else if (!current.Matches(target))
                return false;
        }
        Switch(player, factionId);
        return true;
    }

    void Switch(ServerPlayer player, int factionId)
    {
        if (player.FactionId == factionId)
            return;
        player.FactionId = factionId;
        server.freezeManager.Tick();
        server.SendToPlaying(new ServerSetFactionPacket(player.id, factionId));
    }
}
