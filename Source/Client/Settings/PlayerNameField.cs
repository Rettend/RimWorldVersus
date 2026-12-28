using Multiplayer.Client.Util;
using Multiplayer.Common;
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

    internal static void Save(string name)
    {
        Multiplayer.username = Multiplayer.settings.username = name;
        Multiplayer.settings.Write();
    }
}
