namespace Multiplayer.Common.Networking.Packet;

[PacketDefinition(Packets.Server_PingLocation)]
public record struct ServerPingLocPacket(int playerId, ClientPingLocPacket data) : IPacket
{
    public int playerId = playerId;
    public ClientPingLocPacket data = data;

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref playerId);
        buf.Bind(ref data);
    }
}

public enum PingType : byte
{
    Look = 0, Danger = 1, Help = 2, OnMyWay = 3, Attack = 4, Trade = 5
}

[PacketDefinition(Packets.Client_PingLocation)]
public record struct ClientPingLocPacket(int mapId, int planetTileId, int planetTileLayer, int x, int z) : IPacket
{
    public int mapId = mapId;
    public int planetTileId = planetTileId;
    public int planetTileLayer = planetTileLayer;
    public int x = x, z = z;
    public int thingId = -1;
    public PingType type;
    public int[] factions = [];

    public readonly bool Valid => type <= PingType.Trade && CommsPolicy.Valid(factions) &&
        (mapId == -1
            ? planetTileId >= 0 && planetTileLayer >= 0 && x == 0 && z == 0 && thingId == -1
            : mapId >= 0 && planetTileId == -1 && planetTileLayer == -1 && x >= 0 && z >= 0 && thingId >= -1);

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref mapId);
        buf.Bind(ref planetTileId);
        buf.Bind(ref planetTileLayer);
        buf.Bind(ref x);
        buf.Bind(ref z);
        buf.Bind(ref thingId);
        var id = (byte)type;
        buf.Bind(ref id);
        type = (PingType)id;
        buf.Bind(ref factions, BinderOf.Int(), CommsPolicy.MaxFactions);
    }
}
