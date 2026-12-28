using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class ForeignZones
{
    internal static bool Foreign(Zone zone) =>
        PlayerRelations.Active && zone != null && zone.zoneManager != zone.Map.zoneManager;

    internal static bool CanEdit(Zone zone) =>
        ColonyViewRules.EditSettings(ColonyMapView.Access(Faction.OfPlayer, ColonyMapView.Owner(zone)),
            zone is Zone_Growing or Zone_Stockpile or Zone_Fishing);

    internal static IEnumerable<Gizmo> Settings(Zone zone)
    {
        bool edit = CanEdit(zone);
        if (zone is Zone_Stockpile stockpile)
        {
            if (edit)
                foreach (var gizmo in StorageSettingsClipboard.CopyPasteGizmosFor(stockpile.GetStoreSettings()))
                    yield return gizmo;
            yield break;
        }
        if (zone is not (Zone_Growing or Zone_Fishing)) yield break;
        foreach (var gizmo in zone.GetGizmos())
        {
            if (gizmo is Command_Hide || gizmo is not (Command_SetPlantToGrow or Command_Toggle)) continue;
            if (!edit) gizmo.Disable();
            yield return gizmo;
        }
    }

    internal static IEnumerable<object> At(IEnumerable<object> original, Map map, IntVec3 cell)
    {
        foreach (var obj in original) yield return obj;
        if (!cell.InBounds(map) || !OverlayDrawHandler.ShouldDrawZones || !DebugViewSettings.drawWorldOverlays ||
            WorldComponent_GravshipController.CutsceneInProgress || WorldComponent_GravshipController.GravshipRenderInProgess ||
            map.MpComp() is not { } comp) yield break;
        foreach (var colony in comp.colonyView.visible)
            if (colony.Data.zoneManager.ZoneAt(cell) is { } zone &&
                ColonyViewRules.ShowZone(ColonyMapView.Access(Faction.OfPlayer, colony.Owner), zone.Hidden))
                yield return zone;
    }
}

[HarmonyPatch(typeof(Selector), nameof(Selector.SelectableObjectsUnderMouse))]
static class SelectForeignZone
{
    static void Postfix(ref IEnumerable<object> __result)
    {
        if (PlayerRelations.Active && Multiplayer.InInterface)
            __result = ForeignZones.At(__result, Find.CurrentMap, UI.MouseCell());
    }
}

[HarmonyPatch(typeof(Selector), nameof(Selector.SelectableObjectsAt))]
static class CycleForeignZones
{
    static void Postfix(IntVec3 c, Map map, ref IEnumerable<object> __result)
    {
        if (PlayerRelations.Active && Multiplayer.InInterface)
            __result = ForeignZones.At(__result, map, c);
    }
}

[HarmonyPatch(typeof(Selector), nameof(Selector.SelectInternal))]
static class KeepZoneSelectionTogether
{
    static void Prefix(Selector __instance, object obj)
    {
        if (PlayerRelations.Active && Multiplayer.InInterface && obj is Zone zone &&
            __instance.SelectedZone is { } selected && selected.zoneManager != zone.zoneManager)
            __instance.ClearSelection();
    }
}

[HarmonyPatch(typeof(RenameUIUtility), nameof(RenameUIUtility.DrawRenameButton), typeof(Rect), typeof(IRenameable))]
static class ForeignZoneRename
{
    static bool Prefix(IRenameable __1) => __1 is not Zone zone || !ForeignZones.Foreign(zone);
}

[HarmonyPatch(typeof(InspectPaneFiller), nameof(InspectPaneFiller.DrawInspectString))]
static class ZoneColonyName
{
    static void Prefix(ref string str)
    {
        if (DrawInspectPaneStringMarker.drawingFor is Zone zone && ForeignZones.Foreign(zone) &&
            ColonyMapView.Owner(zone) is { } owner)
            str = owner.Name + "\n" + str;
    }
}

[HarmonyPatch]
static class ReadOnlyZoneTabs
{
    static MethodBase TargetMethod() => MpMethodUtil.GetLambda(typeof(InspectTabBase), nameof(InspectTabBase.DoTabGUI));

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var fill = AccessTools.Method(typeof(InspectTabBase), nameof(InspectTabBase.FillTab));
        foreach (var code in instructions)
            yield return code.Calls(fill) ? CodeInstruction.Call(typeof(ReadOnlyZoneTabs), nameof(Draw)).MoveLabelsFrom(code) : code;
    }

    static void Draw(InspectTabBase tab)
    {
        if (tab is not ITab || Find.Selector?.SelectedZone is not { } zone ||
            !ForeignZones.Foreign(zone) || ForeignZones.CanEdit(zone))
        {
            tab.FillTab();
            return;
        }
        bool enabled = GUI.enabled;
        // RimWorld's draggable controls also check Mouse.IsOver independently of GUI.enabled.
        Widgets.mouseOverScrollViewStack.Push(false);
        try
        {
            GUI.enabled = enabled && Event.current.type == EventType.ScrollWheel;
            tab.FillTab();
        }
        finally
        {
            Widgets.mouseOverScrollViewStack.Pop();
            GUI.enabled = enabled;
        }
    }
}

// FillTab normalizes numeric fields even without input.
[HarmonyPatch(typeof(ITab_Fishing), nameof(ITab_Fishing.FillTab))]
static class ReadOnlyFishingSettings
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var zone = AccessTools.PropertyGetter(typeof(ITab_Fishing), nameof(ITab_Fishing.SelZone));
        foreach (var code in instructions)
        {
            yield return code;
            if (code.Calls(zone)) yield return CodeInstruction.Call(typeof(ReadOnlyFishingSettings), nameof(Preview));
        }
    }

    static Zone_Fishing Preview(Zone_Fishing zone) =>
        ForeignZones.Foreign(zone) && !ForeignZones.CanEdit(zone) ? Gen.MemberwiseClone(zone) : zone;
}

// Vanilla's inspection getters memoize decisions used by fishing jobs.
[HarmonyPatch(typeof(Zone_Fishing), nameof(Zone_Fishing.GetInspectString))]
static class FishingInspection
{
    internal readonly record struct Cache(int PauseTick, bool Paused, int FrozenTick, bool Frozen);

    static void Prefix(Zone_Fishing __instance, out Cache? __state)
    {
        __state = Multiplayer.InInterface
            ? new Cache(__instance.lastPauseCheckTicks, __instance.pausedDueToResourceCount, __instance.cachedFrozenTicks, __instance.cachedIsFrozen)
            : null;
    }

    static void Finalizer(Zone_Fishing __instance, Cache? __state)
    {
        if (__state is not { } old) return;
        __instance.lastPauseCheckTicks = old.PauseTick;
        __instance.pausedDueToResourceCount = old.Paused;
        __instance.cachedFrozenTicks = old.FrozenTick;
        __instance.cachedIsFrozen = old.Frozen;
    }
}
