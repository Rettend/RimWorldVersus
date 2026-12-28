namespace Multiplayer.Common.Networking.Packet;

[PacketDefinition(Packets.Client_Username)]
public record struct ClientUsernamePacket(string username, string? password = null, string previousName = "") : IPacket
{
    public string username = username;
    public string? password = password;
    public string previousName = previousName;

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref username);
        buf.Bind(ref previousName, MultiplayerServer.MaxUsernameLength);
        if (/* reading */ buf.DataRemaining || /* writing */ password != null)
            buf.Bind(ref password!);
    }
}
