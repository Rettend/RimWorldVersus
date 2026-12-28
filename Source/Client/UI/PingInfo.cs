using System;
using Multiplayer.Client.Util;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

public class PingInfo
{
    public int player;
    public int pawnId = -1;
    public PingType type;
    public string label;
    public string TypeLabel => ("MpPing" + type).Translate();
    public int mapId; // Map id or -1 for planet
    public PlanetTile planetTile;
    public Vector3 mapLoc;

    public PlayerInfo PlayerInfo => Multiplayer.session.GetPlayerInfo(player);

    public float y = 1f;
    private float v = -3f;
    private readonly float started = Time.realtimeSinceStartup;
    private float lastTime = Time.time;
    private float bounceAt = Time.time + 2;
    public float timeAlive;

    private float AlphaMult => 1f - Mathf.Clamp01(timeAlive - (PingDuration - 1f));

    public GlobalTargetInfo? Target
    {
        get
        {
            if (mapId == -1)
                return Comms.ValidTile(planetTile.tileId, planetTile.layerId) ? new GlobalTargetInfo(planetTile) : (GlobalTargetInfo?)null;

            if (Find.Maps.GetById(mapId) is { } map && mapLoc.ToIntVec3().InBounds(map))
                return new GlobalTargetInfo(mapLoc.ToIntVec3(), map);

            return null;
        }
    }

    public void Jump()
    {
        if (Comms.Live && Target is { } target) CameraJumper.TryJumpAndSelect(target);
    }

    const float PingDuration = 10f;

    public bool Update()
    {
        if (pawnId >= 0 && Multiplayer.ThingsById.TryGetValue(pawnId, out var t) &&
            t is Pawn && t.Map?.uniqueID == mapId && Comms.Visible(t))
            mapLoc = t.Position.ToVector3Shifted();

        float delta = Mathf.Min(Time.time - lastTime, 0.05f);
        lastTime = Time.time;

        v -= 8f * delta;
        y += v * delta;

        if (y < 0)
        {
            y = 0;
            v = Math.Max(-v / 2f - 0.5f, 0);
        }

        if (Mathf.Abs(v) < 0.0001f && y < 0.05f)
        {
            v = 0f;
            y = 0f;
        }

        if (bounceAt != 0 && Time.time > bounceAt)
        {
            v = 3f;
            bounceAt = Time.time + 2;
        }

        timeAlive = Time.realtimeSinceStartup - started;

        return timeAlive > PingDuration;
    }

    public void DrawAt(Vector2 screenCenter, Color playerColor, float size)
    {
        var typeColor = PingArt.TypeColor(type);
        var colorAlpha = typeColor;
        colorAlpha.a = 0.5f * AlphaMult;

        using (MpStyle.Set(colorAlpha))
            GUI.DrawTexture(
                new Rect(screenCenter - new Vector2(size / 2 - 1, size / 2), new(size, size)),
                MultiplayerStatic.PingBase
            );

        typeColor.a = AlphaMult;
        using (MpStyle.Set(typeColor))
            GUI.DrawTexture(
                new Rect(screenCenter - new Vector2(size / 2, size + y * size), new(size, size)),
                PingArt.Icon(type)
            );

        var name = PlayerInfo?.username + ": " + TypeLabel;
        using var font = MpStyle.Set(GameFont.Tiny).Set(TextAnchor.MiddleCenter);
        var width = Text.CalcSize(name).x + 10;
        var box = new Rect(screenCenter.x - width / 2, screenCenter.y + 6, width, 20);
        Widgets.DrawBoxSolid(box, new Color(0, 0, 0, .65f * AlphaMult));
        playerColor = PingArt.Visible(playerColor);
        playerColor.a = AlphaMult;
        using (MpStyle.Set(playerColor)) Widgets.Label(box, name);
    }

    internal void DrawMinimap(Vector2 pos, Color playerColor, Texture2D ring)
    {
        var pulse = timeAlive % 1.5f / 1.5f;
        playerColor = PingArt.Visible(playerColor);
        playerColor.a = AlphaMult * (1f - pulse);
        using (MpStyle.Set(playerColor)) GUI.DrawTexture(Square(16 + 24 * pulse), ring);
        using (MpStyle.Set(new Color(0, 0, 0, .8f * AlphaMult))) GUI.DrawTexture(Square(24), PingArt.Icon(type));
        var typeColor = PingArt.TypeColor(type);
        typeColor.a = AlphaMult;
        using (MpStyle.Set(typeColor)) GUI.DrawTexture(Square(20), PingArt.Icon(type));

        Rect Square(float size) => new(pos.x - size / 2, pos.y - size / 2, size, size);
    }

    internal void DrawEdge(Vector2 point, Color playerColor, float top)
    {
        if (point.x >= 0 && point.x <= UI.screenWidth && point.y >= 0 && point.y <= UI.screenHeight) return;
        var middle = new Vector2(UI.screenWidth, UI.screenHeight) / 2;
        var d = point - middle;
        var insetY = d.y < 0 ? Mathf.Max(116, top + 26) : 130;
        if (middle.x <= 190 || middle.y <= insetY) return;
        var scale = Mathf.Min((middle.x - 190) / Mathf.Abs(d.x), (middle.y - insetY) / Mathf.Abs(d.y));
        var pos = middle + d * scale;
        var hit = new Rect(pos.x - 24, pos.y - 24, 48, 48);
        playerColor = PingArt.Visible(playerColor);
        playerColor.a = AlphaMult;
        using (MpStyle.Set(playerColor))
        {
            var tip = pos + d.normalized * 14;
            Widgets.DrawTextureRotated(new Rect(tip.x - 11, tip.y - 11, 22, 22),
                PingArt.Arrow ?? MultiplayerStatic.PingPin, Mathf.Atan2(d.x, -d.y) * Mathf.Rad2Deg);
        }
        var typeColor = PingArt.TypeColor(type);
        typeColor.a = AlphaMult;
        using (MpStyle.Set(typeColor))
        {
            var icon = pos - d.normalized * 8;
            GUI.DrawTexture(new Rect(icon.x - 13, icon.y - 13, 26, 26), PingArt.Icon(type));
        }
        if (!Find.WindowStack.MouseObscuredNow && CommsOverlay.LeftClick(hit)) Jump();
    }
}
