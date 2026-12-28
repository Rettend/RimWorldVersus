using Multiplayer.Client.Util;
using Multiplayer.Common;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

internal static class PlayerNameField
{
    internal const string Control = "MpPlayerName";

    internal static string Draw(Rect rect, string name, float labelWidth)
    {
        using (MpStyle.Set(TextAnchor.MiddleRight))
            Widgets.Label(rect.Width(labelWidth), "MpVersusYourName".Translate() + ":  ");
        rect.xMin += labelWidth;
        GUI.SetNextControlName(Control);
        return Widgets.TextField(rect, name);
    }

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
