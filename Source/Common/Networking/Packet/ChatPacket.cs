namespace Multiplayer.Common.Networking.Packet;

[PacketDefinition(Packets.Server_Chat)]
public record struct ServerChatPacket : IPacket
{
    public string msg;
    public bool rawMessage;
    public int playerId = -1;
    public bool allies;

    public ServerChatPacket() { }

    public static ServerChatPacket Create(string msg) => new() { msg = msg.Trim() };
    public static ServerChatPacket CreateRaw(string msg) => new() { msg = msg.Trim(), rawMessage = true };

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref msg);
        buf.Bind(ref rawMessage);
        buf.Bind(ref playerId);
        buf.Bind(ref allies);
    }
}

[PacketDefinition(Packets.Client_Chat)]
public record struct ClientChatPacket : IPacket
{
    public string msg;
    public bool helpOnlyUsableCommands;
    public int[] factions = [];

    public ClientChatPacket() { }

    public static ClientChatPacket Create(string msg, bool helpOnlyUsableCommands = false) => new()
    {
        msg = msg.Trim(),
        helpOnlyUsableCommands = helpOnlyUsableCommands
    };

    public void Bind(PacketBuffer buf)
    {
        buf.Bind(ref msg, 512);
        buf.Bind(ref helpOnlyUsableCommands);
        buf.Bind(ref factions, BinderOf.Int(), CommsPolicy.MaxFactions);
    }
}
