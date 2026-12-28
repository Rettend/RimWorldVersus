using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Multiplayer.Client.Util;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

[HarmonyPatch(typeof(UIRoot_Play), nameof(UIRoot_Play.UIRootOnGUI))]
public class LocationPings
{
    public readonly List<PingInfo> pings = new();
    public bool alertHidden;
    private int pingJumpCycle;
    private KeyCode key;
    private float down;
    private Vector2 center;
    private int mapId;
    private IntVec3 cell;
    private PlanetTile tile;
    private int layerId;
    private int blockedButtons;
    private int[] windows;
    private int cancelFrame = -1;
    private bool Wheel => key != KeyCode.None && Time.realtimeSinceStartup - down >= 0.2f;
    private static bool Shift => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

    private bool CanStart => Comms.Live && Multiplayer.settings.enablePings && Application.isFocused &&
        !Find.WindowStack.NonImmediateDialogWindowOpen && !Find.WindowStack.AnyWindowAbsorbingAllInput &&
        !Find.WindowStack.AnySearchWidgetFocused && ChatWindow.Opened == null;

    private static IEnumerable<int> WindowIds => Find.WindowStack.Windows.Where(w => w is not ImmediateWindow).Select(w => w.ID);

    private bool SameView => mapId == (Find.CurrentMap?.uniqueID ?? -1) && tile.Valid == WorldRendererUtility.WorldSelected &&
        (!tile.Valid || layerId == Find.WorldSelector.SelectedLayer?.LayerID) && WindowIds.SequenceEqual(windows);

    public void UpdatePing()
    {
        if (!Application.isFocused) blockedButtons = 0;
        if (!Comms.Live)
        {
            key = KeyCode.None;
            pings.Clear();
            return;
        }

        for (int i = pings.Count - 1; i >= 0; i--)
            if (pings[i].Update() || pings[i].PlayerInfo == null || pings[i].Target == null)
                pings.RemoveAt(i);

        if (key != KeyCode.None && (!CanStart || !SameView))
        {
            key = KeyCode.None;
            return;
        }

        if (key == KeyCode.None)
        {
            var mouse = Multiplayer.settings.sendPingButton;
            if (!CanStart) return;
            if (MultiplayerStatic.PingKeyDef.JustPressed &&
                KeyPrefs.KeyPrefsData.keyPrefs.TryGetValue(MultiplayerStatic.PingKeyDef, out var binding))
                Start(Input.GetKeyDown(binding.keyBindingA) ? binding.keyBindingA : binding.keyBindingB);
            else if (mouse.HasValue && Input.GetKeyDown(mouse.Value))
                Start(mouse.Value);
            else if (Multiplayer.settings.jumpToPingButton is { } jump &&
                     (jump == KeyCode.Mouse2 ? MpInput.Mouse2UpWithoutDrag : Input.GetKeyDown(jump)))
            {
                if (Shift) alertHidden = true;
                else if (pings.Any()) pings[GenMath.PositiveMod(++pingJumpCycle, pings.Count)].Jump();
            }
        }

        if (key == KeyCode.None) return;
        if (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Mouse1))
        {
            cancelFrame = Time.frameCount;
            key = KeyCode.None;
            return;
        }
        if (Input.GetKeyUp(key))
        {
            var kind = Wheel ? Selection() : PingType.Look;
            var dragged = key == KeyCode.Mouse2 && !Wheel && !MpInput.Mouse2UpWithoutDrag;
            key = KeyCode.None;
            if (kind == null || dragged) return;
            if (tile.Valid)
                Comms.SendPing(kind.ToString(), Shift, tileId: tile.tileId, layerId: tile.layerId);
            else
                Comms.SendPing(kind.ToString(), Shift, mapId, cell.x, cell.z);
        }
        else if (!Input.GetKey(key)) key = KeyCode.None;
    }

    private void Start(KeyCode pressed)
    {
        var map = Find.CurrentMap;
        mapId = map?.uniqueID ?? -1;
        tile = PlanetTile.Invalid;
        if (WorldRendererUtility.WorldSelected)
        {
            if (Find.WorldSelector.SelectedLayer is not { } layer) return;
            layerId = layer.LayerID;
            tile = GenWorld.MouseTile();
            if (!tile.Valid) tile = GenWorld.MouseTile(true);
            if (!tile.Valid) return;
        }
        else
        {
            cell = UI.MouseMapPosition().ToIntVec3();
            if (map == null || !cell.InBounds(map)) return;
        }
        windows = WindowIds.ToArray();
        key = pressed;
        down = Time.realtimeSinceStartup;
        center = UI.MousePositionOnUIInverted;
    }

    private PingType? Selection()
    {
        var delta = UI.MousePositionOnUIInverted - center;
        return CommsFeed.Slice(delta.x, delta.y);
    }

    static void Prefix() => Multiplayer.session?.locationPings.Capture();

    private void Capture()
    {
        var e = Event.current;
        if (e.type == EventType.MouseDown) blockedButtons &= ~(1 << e.button);
        if (e.type == EventType.MouseUp && (blockedButtons & (1 << e.button)) != 0)
        {
            blockedButtons &= ~(1 << e.button);
            e.Use();
            return;
        }
        if (cancelFrame == Time.frameCount)
        {
            if (e.type == EventType.MouseDown || e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                if (e.type == EventType.MouseDown) blockedButtons |= 1 << e.button;
                e.Use();
            }
            return;
        }
        if (key == KeyCode.None) return;
        if (!CanStart || !SameView)
        {
            key = KeyCode.None;
            return;
        }
        if (e.type == EventType.MouseDown)
        {
            blockedButtons |= 1 << e.button;
            if (e.button == 1) key = KeyCode.None;
            e.Use();
        }
        else if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
        {
            key = KeyCode.None;
            e.Use();
        }
        else if (e.type == EventType.MouseDrag || e.type == EventType.ScrollWheel || e.isKey && e.keyCode == key)
            e.Use();
    }

    static void Postfix()
    {
        if (Event.current.type == EventType.Repaint && Multiplayer.session?.locationPings is { Wheel: true } owner)
            owner.DrawWheel();
    }

    private void DrawWheel()
    {
        const float width = CommsFeed.WheelWidth;
        const float icon = width * .17f;
        var rect = new Rect(center.x - width / 2, center.y - width / 2, width, width);
        var session = Multiplayer.session;
        var highlight = PingArt.Visible(session.GetPlayerInfo(session.playerId)?.color ?? Color.white);
        if (PingArt.WheelBase != null) GUI.DrawTexture(rect, PingArt.WheelBase);
        else Widgets.DrawWindowBackground(rect);
        var selected = Selection();
        using var style = MpStyle.Set(GameFont.Tiny).Set(TextAnchor.MiddleCenter);
        for (int i = 0; i < 5; i++)
        {
            var type = CommsFeed.Clockwise[i];
            var angle = i * 72f;
            if (type == selected && PingArt.WheelSegment != null)
                using (MpStyle.Set(highlight)) Widgets.DrawTextureRotated(rect, PingArt.WheelSegment, angle);
            var pos = center + new Vector2(Mathf.Sin(angle * Mathf.Deg2Rad), -Mathf.Cos(angle * Mathf.Deg2Rad)) * (width * .32f);
            using var tint = MpStyle.Set(type == selected && PingArt.WheelSegment == null ? highlight : Color.white);
            GUI.DrawTexture(new Rect(pos.x - icon / 2, pos.y - icon / 2, icon, icon), PingArt.Icon(type));
            Widgets.Label(new Rect(pos.x - 47, pos.y + 17, 94, 22), ("MpPing" + type).Translate());
        }
    }
}

[StaticConstructorOnStartup]
internal static class PingArt
{
    private static Texture2D Load(string name) => ContentFinder<Texture2D>.Get("Multiplayer/Pings/" + name, false);
    private static readonly Texture2D[] icons = System.Enum.GetValues<PingType>().Select(t => Load(t.ToString())).ToArray();
    internal static readonly Texture2D WheelBase = Load("WheelBase"), WheelSegment = Load("WheelSegment"), Arrow = Load("EdgeArrow");
    internal static Color Visible(Color color)
    {
        Color.RGBToHSV(color, out var h, out var s, out var v);
        if (v >= .9f) return color;
        return Color.HSVToRGB(h, Mathf.Min(s, .76f), Mathf.Max(v, .9f));
    }

    internal static Texture2D Icon(PingType type) => icons[(int)type] ?? MultiplayerStatic.PingPin;
}