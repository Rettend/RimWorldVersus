using HarmonyLib;
using Multiplayer.Client.AsyncTime;
using Multiplayer.Client.Util;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client;

[HarmonyPatch(typeof(ColonistBar), nameof(ColonistBar.ColonistBarOnGUI))]
static class SharedPauseOverlay
{
    const float Margin = 12f;
    const float IconSize = 44f;
    const float LineGap = 32f;
    const float LineLength = 150f;

    [HarmonyPriority(Priority.Last)]
    static void Postfix(ColonistBar __instance)
    {
        if (Event.current.type != EventType.Repaint || Multiplayer.Client == null || Multiplayer.IsReplay ||
            TickPatch.Simulating || !TickPatch.ShouldHandle || WorldRendererUtility.WorldSelected ||
            Find.CurrentMap == null)
            return;

        var time = Find.CurrentMap.AsyncTime();
        if (time == null || !time.Paused && !TickPatch.Frozen)
            return;

        var label = Factions.SharedMapSetupLock.OwnerName is { } owner
            ? "MpVersusSettingUp".Translate(owner)
            : "Paused".Translate().CapitalizeFirst();
        // A session/menu or server hold can stop a map without a manual time change.
        // Never credit the underlying desired speed's author for that hold.
        if (!TickPatch.Frozen && time.ActualRateMultiplier(TimeSpeed.Normal) != 0f)
        {
            int author = Find.World.GetComponent<SharedPauseOverlayState>()?.GetAuthor(time.TickableId)
                ?? ScheduledCommand.NoPlayer;
            var player = Multiplayer.session.GetPlayerInfo(author);
            if (player != null && !player.username.NullOrEmpty())
                label = "MpSharedPauseBy".Translate(player.username);
        }

        float center = UI.screenWidth / 2f;
        float top = ColonistBarBottom(__instance) + Margin;
        float length = Mathf.Min(LineLength, center - LineGap - Margin);

        using (MpStyle.Set(Color.white).Set(GameFont.Small).Set(TextAnchor.UpperCenter).Set(WordWrap.NoWrap))
        {
            var lineColor = new Color(1f, 1f, 1f, 0.55f);
            float lineY = top + IconSize / 2f;
            if (length > 0f)
            {
                Widgets.DrawRectFast(new Rect(center - LineGap - length, lineY, length, 1f), lineColor);
                Widgets.DrawRectFast(new Rect(center + LineGap, lineY, length, 1f), lineColor);
            }

            Widgets.DrawRectFast(new Rect(center - 11f, top + 5f, 7f, 34f), Color.white);
            Widgets.DrawRectFast(new Rect(center + 4f, top + 5f, 7f, 34f), Color.white);
            float width = Mathf.Min(600f, UI.screenWidth - Margin * 2f);
            Widgets.Label(new Rect(center - width / 2f, top + IconSize + 2f, width, Text.LineHeight), label);
        }
    }

    static float ColonistBarBottom(ColonistBar bar)
    {
        // These are UI-space rectangles, already adjusted for UI scale and all bar rows.
        // A spectator's bar is suppressed by ColonistBarTimeControl's native MP patch.
        if (!bar.Visible || !Find.PlaySettings.showColonistBar ||
            Multiplayer.RealPlayerFaction == Multiplayer.WorldComp.spectatorFaction)
            return 0f;

        var entries = bar.Entries;
        var locations = bar.DrawLocs;
        float bottom = 0f;
        int previousGroup = -1;
        for (int i = 0; i < entries.Count && i < locations.Count; i++)
        {
            var entry = entries[i];
            if (entry.group != previousGroup)
            {
                // Include the native multiplayer controls immediately below each frame.
                bottom = Mathf.Max(bottom, bar.drawer.GroupFrameRect(entry.group).yMax + TimeControls.TimeButSize.y);
                previousGroup = entry.group;
            }

            var pawn = entry.pawn;
            if (pawn?.equipment?.Primary is not { } weapon || !weapon.def.IsWeapon ||
                !(Prefs.ShowWeaponsUnderPortraitMode == ShowWeaponsUnderPortraitMode.Always ||
                  Prefs.ShowWeaponsUnderPortraitMode == ShowWeaponsUnderPortraitMode.WhileDrafted && pawn.Drafted))
                continue;

            // Match the rendered weapon rectangle rather than assuming portraits are the bottom.
            var rect = new Rect(locations[i], bar.Size);
            var weaponRect = new Rect(rect.x, rect.y + rect.height * 1.05f, rect.width, rect.height).ScaledBy(0.75f);
            bottom = Mathf.Max(bottom, weaponRect.yMax);
        }

        return bottom;
    }
}
