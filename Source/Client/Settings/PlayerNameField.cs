using Multiplayer.Client.Util;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

internal static class PlayerNameField
{
    internal static string Draw(Rect rect, string name, float labelWidth) =>
        MpUI.TextEntryLabeled(rect, "MpVersusYourName".Translate() + ":  ", name, labelWidth);

    internal static bool Check(string name)
    {
        if (MultiplayerServer.ValidateUsername(name) == null) return true;
        Messages.Message("MpVersusInvalidName".Translate(), MessageTypeDefOf.RejectInput, false);
        return false;
    }

    internal static ClientUsernamePacket JoinPacket(string name, string password = null)
    {
        var previous = Multiplayer.settings.lastMultiplayerName;
        if (Multiplayer.arbiterInstance || MultiplayerServer.ValidateUsername(previous) != null)
            previous = "";
        return new ClientUsernamePacket(name, password, previous);
    }

    internal static void Confirm(string name)
    {
        if (Multiplayer.arbiterInstance) return;
        if (Multiplayer.username == name && Multiplayer.settings.username == name && Multiplayer.settings.lastMultiplayerName == name)
            return;
        Multiplayer.settings.lastMultiplayerName = name;
        Save(name);
    }

    internal static void Save(string name)
    {
        Multiplayer.username = Multiplayer.settings.username = name;
        Multiplayer.settings.Write();
    }
}
