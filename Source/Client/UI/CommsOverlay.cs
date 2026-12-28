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
        var top = 0f;
        var bar = Find.ColonistBar;
        if (bar.Visible)
            foreach (var pos in bar.DrawLocs)
                top = Mathf.Max(top, pos.y + bar.Size.y + 24);

        if (!WorldRendererUtility.WorldSelected && Find.CurrentMap is { } map)
            foreach (var ping in session.locationPings.pings)
                if (ping.mapId == map.uniqueID && ping.PlayerInfo is { } player)
                    ping.DrawEdge(ping.mapLoc.MapToUIPosition(), player.color, top);

        if (Event.current.type != EventType.Repaint) return;
        var open = ChatWindow.Opened != null;
        var start = Messages.MessagesTopLeftStandard;
        if (Find.ActiveLesson.ActiveLessonVisible) start.y += Find.ActiveLesson.Current.MessagesYOffset;
        start.y = Mathf.Max(top + 2, start.y + Messages.liveMessages.Count * 26);
        foreach (var native in Messages.liveMessages)
            start.y = Mathf.Max(start.y, native.lastDrawRect.yMax + 2f);
        var now = Time.realtimeSinceStartup;
        GUIStyle style = null;
        var shown = 0;
        for (var i = session.messages.Count - 1; i >= 0; i--)
        {
            if (session.messages[i] is not CommsMessage { show: true } line) continue;
            var alpha = Mathf.Clamp01(8f - (now - line.at));
            if (open || alpha <= 0f || shown >= 6)
            {
                line.show = false;
                continue;
            }
            if (start.y + 26 > UI.screenHeight - 100) break;
            style ??= new GUIStyle(Text.CurFontStyle)
            {
                richText = false, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft
            };
            var content = new GUIContent(line.Msg);
            var width = Math.Min(style.CalcSize(content).x + 2f, UI.screenWidth - start.x - 170);
            var hit = new Rect(start.x, start.y, width, 22f).ExpandedBy(6f, 2f);
            Find.WindowStack.ImmediateWindow(Gen.HashCombineInt(15924071, shown++), hit, WindowLayer.Super, () =>
            {
                if (!Comms.Live || Multiplayer.session != session || ChatWindow.Opened != null) return;
                var rect = hit.AtZero();
                if (Message.ShouldDrawBackground)
                    Widgets.DrawBoxSolid(rect, new Color(.15f, .15f, .15f, .8f * alpha));
                using (MpStyle.Set(new Color(1, 1, 1, alpha)))
                {
                    Widgets.DrawHighlightIfMouseover(rect);
                    GUI.Label(rect.ContractedBy(6f, 2f), content, style);
                }
                if (LeftClick(rect)) line.Activate();
            }, doBackground: false, shadowAlpha: 0f);
            start.y += 26;
        }
    }

    internal static bool LeftClick(Rect rect)
    {
        var e = Event.current;
        if (e.type != EventType.MouseDown || e.button != 0 || !Mouse.IsOver(rect)) return false;
        e.Use();
        return true;
    }
}