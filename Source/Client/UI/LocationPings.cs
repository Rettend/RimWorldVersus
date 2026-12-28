using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Multiplayer.Client.Util;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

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

    private bool editing;
    private bool sawInsert;
    private Vector2 origin;
    private float lastShift = float.NegativeInfinity;
    private bool RecentShift => PingInput.RecentShift(Time.realtimeSinceStartup, lastShift);

    private bool Available => Comms.Live && Multiplayer.settings.enablePings && Application.isFocused &&
        !Find.WindowStack.AnyWindowAbsorbingAllInput;

    private static bool OverWindow(Vector2 pos)
    {
        var stack = Find.WindowStack;
        for (int i = 0; i < stack.Count; i++)
        {
            var window = stack[i];
            if (window is ImmediateWindow { doWindowBackground: false, absorbInputAroundWindow: false }) continue;
            if (window.windowRect.Contains(pos)) return true;
        }
        return false;
    }

    private static IEnumerable<int> WindowIds => Find.WindowStack.Windows.Where(w => w is not ImmediateWindow).Select(w => w.ID);

    private bool SameView => mapId == (Find.CurrentMap?.uniqueID ?? -1) && tile.Valid == WorldRendererUtility.WorldSelected &&
        (!tile.Valid || layerId == Find.WorldSelector.SelectedLayer?.LayerID) && !WindowIds.Except(windows).Any();

    private void Cancel()
    {
        if (key == KeyCode.None) return;
        cancelFrame = Time.frameCount;
        key = KeyCode.None;
    }

    public void UpdatePing()
    {
        if (!Application.isFocused)
        {
            blockedButtons = 0;
            editing = false;
        }
        if (Shift || Input.GetKeyUp(KeyCode.LeftShift) || Input.GetKeyUp(KeyCode.RightShift))
            lastShift = Time.realtimeSinceStartup;
        if (!Comms.Live)
        {
            Cancel();
            return;
        }

        for (int i = pings.Count - 1; i >= 0; i--)
            if (pings[i].Update() || pings[i].PlayerInfo == null || pings[i].Target == null)
                pings.RemoveAt(i);

        if (!Available || key != KeyCode.None && !SameView)
        {
            Cancel();
            return;
        }

        if (key == KeyCode.None)
        {
            var mouse = Multiplayer.settings.sendPingButton;
            if (mouse.HasValue && Input.GetKeyDown(mouse.Value))
                Start(mouse.Value);
            else if (KeyPrefs.KeyPrefsData.keyPrefs.TryGetValue(MultiplayerStatic.PingKeyDef, out var binding) &&
                     (Input.GetKeyDown(binding.keyBindingA) || Input.GetKeyDown(binding.keyBindingB)))
                Start(Input.GetKeyDown(binding.keyBindingA) ? binding.keyBindingA : binding.keyBindingB);
            else if (binding != null && RecentShift && Input.GetKeyDown(KeyCode.Insert) &&
                     (binding.keyBindingA == KeyCode.Keypad0 || binding.keyBindingB == KeyCode.Keypad0))
                Start(KeyCode.Keypad0);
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
            Cancel();
            return;
        }

        if (key == KeyCode.Keypad0 && (Input.GetKey(KeyCode.Insert) || Input.GetKeyDown(KeyCode.Insert))) sawInsert = true;
        var released = Input.GetKeyUp(key);
        var decision = PingInput.Decide(key == KeyCode.Keypad0, Input.GetKey(key), released,
            Input.GetKey(KeyCode.Insert), Input.GetKeyUp(KeyCode.Insert), RecentShift || sawInsert,
            key == KeyCode.Mouse2 && (MpInput.dragging || released && !MpInput.Mouse2UpWithoutDrag));
        if (decision == PingRelease.Wait) return;
        var kind = Wheel ? Selection() : PingType.Look;
        Cancel();
        if (decision == PingRelease.Cancel || kind == null) return;
        var allies = decision == PingRelease.Allies;
        var error = tile.Valid
            ? Comms.SendPing(kind.ToString(), allies, tileId: tile.tileId, layerId: tile.layerId)
            : Comms.SendPing(kind.ToString(), allies, mapId, cell.x, cell.z);
        if (error != null) SoundDefOf.ClickReject.PlayOneShotOnCamera();
    }

    private void Start(KeyCode pressed)
    {
        var cursor = UI.MousePositionOnUIInverted;
        if (!PingInput.AllowStart(pressed is >= KeyCode.Mouse0 and <= KeyCode.Mouse6,
                editing || Find.WindowStack.AnySearchWidgetFocused, OverWindow(cursor))) return;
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
        sawInsert = false;
        origin = cursor;
        down = Time.realtimeSinceStartup;
        const float radius = CommsFeed.WheelWidth / 2;
        center = new Vector2(Mathf.Clamp(cursor.x, radius, UI.screenWidth - radius),
            Mathf.Clamp(cursor.y, radius, UI.screenHeight - radius));
    }

    private PingType? Selection()
    {
        if ((UI.MousePositionOnUIInverted - origin).sqrMagnitude < 4f) return null;
        var delta = UI.MousePositionOnUIInverted - center;
        return CommsFeed.Slice(delta.x, delta.y);
    }

    static void Prefix() => Multiplayer.session?.locationPings.Capture();

    private void Capture()
    {
        var e = Event.current;
        if (e.shift) lastShift = Time.realtimeSinceStartup;
        if (e.type == EventType.MouseDown) blockedButtons &= ~(1 << e.button);
        if (e.type == EventType.MouseUp && (blockedButtons & (1 << e.button)) != 0)
        {
            blockedButtons &= ~(1 << e.button);
            e.Use();
            return;
        }
        if (key == KeyCode.None && cancelFrame != Time.frameCount) return;
        if (key == KeyCode.None && e.type == EventType.MouseDrag && e.button == 2 && MpInput.dragging) return;

        if (e.type == EventType.MouseDown)
        {
            blockedButtons |= 1 << e.button;
            if (e.button == 1) Cancel();
            e.Use();
        }
        else if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
        {
            Cancel();
            e.Use();
        }
        else if (e.type == EventType.MouseDrag || e.type == EventType.ScrollWheel ||
                 e.isKey && (e.keyCode == key || key == KeyCode.Keypad0 && e.keyCode == KeyCode.Insert))
            e.Use();

        if (key != KeyCode.None && (!Available || !SameView)) Cancel();
    }

    static void Postfix()
    {
        if (Multiplayer.session?.locationPings is not { } owner) return;
        var control = GUIUtility.keyboardControl;
        owner.editing = control != 0 && GUIUtility.QueryStateObject(typeof(TextEditor), control) is TextEditor;
        if (Event.current.type == EventType.Repaint && owner.Wheel) owner.DrawWheel();
    }

    private void DrawWheel()
    {
        const float width = CommsFeed.WheelWidth;
        const float icon = width * .17f;
        var rect = new Rect(center.x - width / 2, center.y - width / 2, width, width);
        if (PingArt.WheelBase != null) GUI.DrawTexture(rect, PingArt.WheelBase);
        else Widgets.DrawWindowBackground(rect);
        var selected = Selection();
        using var style = MpStyle.Set(GameFont.Tiny).Set(TextAnchor.MiddleCenter);
        if (RecentShift || sawInsert) Widgets.Label(new Rect(center.x - 35, center.y - 11, 70, 22), "MpCommsAllies".Translate());
        for (int i = 0; i < 5; i++)
        {
            var type = CommsFeed.Clockwise[i];
            var angle = i * 72f;
            if (type == selected && PingArt.WheelSegment != null)
                Widgets.DrawTextureRotated(rect, PingArt.WheelSegment, angle);
            var pos = center + new Vector2(Mathf.Sin(angle * Mathf.Deg2Rad), -Mathf.Cos(angle * Mathf.Deg2Rad)) * (width * .32f);
            using (MpStyle.Set(PingArt.TypeColor(type))) GUI.DrawTexture(new Rect(pos.x - icon / 2, pos.y - icon / 2, icon, icon), PingArt.Icon(type));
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

    internal static Color TypeColor(PingType type) => type switch
    {
        PingType.Danger => new Color(1f, .82f, .2f),
        PingType.Help => new Color(1f, .5f, .85f),
        PingType.OnMyWay => new Color(.35f, .7f, 1f),
        PingType.Attack => new Color(1f, .3f, .24f),
        PingType.Trade => new Color(.4f, .88f, .42f),
        _ => new Color(.96f, .96f, .96f)
    };

    internal static Texture2D Icon(PingType type) => icons[(int)type] ?? MultiplayerStatic.PingPin;
}