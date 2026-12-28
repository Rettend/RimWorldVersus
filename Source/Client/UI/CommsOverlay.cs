using System;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

internal sealed class CommsMessage(string line, PingInfo ping, bool showOnScreen) : ChatMsg_Text(line, true)
{
    internal bool show = showOnScreen;
    internal readonly float at = Time.realtimeSinceStartup;
    public override bool Clickable => ping != null;
    public override void Click() => ping?.Jump();

    internal void Activate()
    {
        if (ping == null) ChatWindow.OpenChat();
        else ping.Jump();
    }
}

[HarmonyPatch(typeof(Messages), nameof(Messages.MessagesDoGUI))]
internal static class CommsOverlay
{
    static void Postfix()
    {
        if (!Comms.Live) return;
        var session = Multiplayer.session;
        if (!WorldRendererUtility.WorldSelected && Find.CurrentMap is { } map)
            foreach (var ping in session.locationPings.pings)
                if (ping.mapId == map.uniqueID && ping.PlayerInfo is { } player)
                    ping.DrawEdge(ping.mapLoc.MapToUIPosition(), player.color);

        var open = ChatWindow.Opened != null;
        var start = Messages.MessagesTopLeftStandard;
        if (Find.ActiveLesson.ActiveLessonVisible) start.y += Find.ActiveLesson.Current.MessagesYOffset;
        start.y += Messages.liveMessages.Count * 26;
        foreach (var native in Messages.liveMessages)
            start.y = Mathf.Max(start.y, native.lastDrawRect.yMax + 2f);
        var now = Time.realtimeSinceStartup;
        GUIStyle style = null;
        for (var i = session.messages.Count - 1; i >= 0; i--)
        {
            if (session.messages[i] is not CommsMessage { show: true } line) continue;
            var alpha = Mathf.Clamp01(8f - (now - line.at));
            if (open || alpha <= 0f)
            {
                line.show = false;
                continue;
            }
            style ??= new GUIStyle(Text.CurFontStyle) { richText = false, wordWrap = false, clipping = TextClipping.Clip };
            var content = new GUIContent(line.Msg);
            var width = Math.Min(style.CalcSize(content).x + 2f, UI.screenWidth - start.x - 24);
            var rect = new Rect(start.x, start.y, width, 22f);
            var hit = rect.ExpandedBy(6f, 2f);
            if (Message.ShouldDrawBackground)
                Widgets.DrawBoxSolid(hit, new Color(.15f, .15f, .15f, .8f * alpha));
            using (MpStyle.Set(new Color(1, 1, 1, alpha)))
            {
                Widgets.DrawHighlightIfMouseover(hit);
                GUI.Label(rect, content, style);
            }
            if (!Find.WindowStack.MouseObscuredNow && Widgets.ButtonInvisible(hit, false))
            {
                line.Activate();
                return;
            }
            start.y += 26;
        }
    }
}