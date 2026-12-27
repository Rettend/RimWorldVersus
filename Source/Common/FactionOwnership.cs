using System.Collections.Generic;
using System.Linq;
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
        if (!reporter.IsHost || !pending.TryGetValue(sequence, out var owner))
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
                owners[factionId] = target;
                var writer = new ByteWriter();
                writer.WriteInt32(factionId);
                target.Write(writer);
                server.commands.Send(CommandType.TransferFaction, ScheduledCommand.NoFaction, ScheduledCommand.Global, writer.ToArray());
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
