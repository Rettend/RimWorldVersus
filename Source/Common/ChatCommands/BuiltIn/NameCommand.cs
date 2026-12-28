namespace Multiplayer.Common.ChatCommands;

[ChatCommand("name", Description = "Change your player name.", Usage = "name <username>")]
public class NameCommand : ChatCommand
{
    public override void Execute(ChatCommandContext context)
    {
        if (context.Source is not ServerPlayer player)
            context.Source.SendMsg("Only players can change their name.");
        else if (context.RawArgs.Count != 1)
            player.SendMsg("Usage: /name NewName");
        else if (Server.playerManager.Rename(player, context.RawArgs[0]) is { } reason)
            player.SendMsg(reason);
    }
}
