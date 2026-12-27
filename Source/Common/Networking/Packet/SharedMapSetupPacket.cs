namespace Multiplayer.Common.Networking.Packet;

[PacketDefinition(Packets.Client_SharedMapSetup)]
public record struct ClientSharedMapSetupPacket(bool begin, int mapId, int requestId = 0, bool renew = false, int cancelOwner = -1) : IPacket
{
    public bool renew = renew;
    public int cancelOwner = cancelOwner;
    public bool begin = begin;
    public int mapId = mapId;
    public int requestId = requestId;

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref begin);
        buf.Bind(ref mapId);
        buf.Bind(ref requestId);
        buf.Bind(ref renew);
        buf.Bind(ref cancelOwner);
    }
}

[PacketDefinition(Packets.Server_SharedMapSetup)]
public record struct ServerSharedMapSetupPacket(bool granted, int mapId, int gameTimer, int requestId = 0, bool unknownMap = false) : IPacket
{
    public bool granted = granted;
    public bool unknownMap = unknownMap;
    public int mapId = mapId;
    public int gameTimer = gameTimer;
    public int requestId = requestId;

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref granted);
        buf.Bind(ref unknownMap);
        buf.Bind(ref mapId);
        buf.Bind(ref gameTimer);
        buf.Bind(ref requestId);
    }
}
