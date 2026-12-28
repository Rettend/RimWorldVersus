using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(AreaManager), nameof(AreaManager.AreaManagerUpdate))]
static class AlliedAreas
{
    static void Prefix(AreaManager __instance)
    {
        var map = __instance.map;
        if (!PlayerRelations.Active || map != Find.CurrentMap || map.MpComp() is not { } comp ||
            Multiplayer.RealPlayerFaction is not { } actor || !comp.factionData.TryGetValue(actor.loadID, out var local) ||
            local.areaManager != __instance) return;

        var view = comp.colonyView;
        var hovered = view.hoveredArea;
        view.hoveredArea = null;
        if (Find.ScreenshotModeHandler.Active) return;
        foreach (var colony in view.visible)
        {
            if (colony.View != ColonyView.Allied) continue;
            var manager = colony.Data.areaManager;
            foreach (var area in __instance.AllAreas)
            {
                if (area.drawer?.wantDraw != true) continue;
                Area match = area switch
                {
                    Area_Home => manager.Home,
                    Area_BuildRoof => manager.BuildRoof,
                    Area_NoRoof => manager.NoRoof,
                    Area_SnowOrSandClear => manager.SnowOrSandClear,
                    Area_PollutionClear => manager.PollutionClear,
                    _ => null
                };
                if (match != null) Draw(match, colony.Color);
                if (area != ModCompat.Cleaning.Selected(local)) continue;
                var cleaning = ModCompat.Cleaning.Selected(colony.Data);
                if (cleaning != match && cleaning != hovered) Draw(cleaning, colony.Color);
            }
            if (hovered?.areaManager == manager && manager.AllAreas.Contains(hovered))
                Draw(hovered, colony.Color);
        }
    }

    static void Draw(Area area, Color color)
    {
        var drawer = area.Drawer;
        if (drawer.dirty) drawer.RegenerateMesh();
        color.a = 0.13f;
        var material = SolidColorMaterials.SimpleSolidColorMaterial(color);
        material.renderQueue = 3649;
        foreach (var mesh in drawer.meshes)
            Graphics.DrawMesh(mesh, Vector3.zero, Quaternion.identity, material, 0);
    }
}

[HarmonyPatch(typeof(Dialog_ManageAreas), nameof(Dialog_ManageAreas.InitialSize), MethodType.Getter)]
static class RoomForAlliedAreas
{
    static void Postfix(Dialog_ManageAreas __instance, ref Vector2 __result)
    {
        if (!PlayerRelations.Active || __instance.map.MpComp() is not { } comp) return;
        foreach (var colony in comp.colonyView.visible)
            if (colony.View == ColonyView.Allied && colony.Data.areaManager.Get<Area_Allowed>() != null)
            {
                __result += new Vector2(18f, 150f);
                return;
            }
    }
}

[HarmonyPatch(typeof(Dialog_ManageAreas), nameof(Dialog_ManageAreas.DoWindowContents))]
static class AlliedAllowedAreas
{
    const float LocalHeight = AreaManager.MaxAllowedAreas * 30f + 6f;

    static void Prefix(Dialog_ManageAreas __instance, ref Rect inRect, out ColonyMapView __state)
    {
        __state = null;
        if (!PlayerRelations.Active || __instance.map.MpComp() is not { } comp) return;
        var view = comp.colonyView;
        int rows = 0;
        foreach (var colony in view.visible)
        {
            if (colony.View != ColonyView.Allied) continue;
            bool first = true;
            foreach (var area in colony.Data.areaManager.AllAreas)
            {
                if (area is not Area_Allowed) continue;
                rows += first ? 2 : 1;
                first = false;
            }
        }
        if (rows == 0) return;
        __state = view;
        var outer = inRect;
        outer.height -= Window.CloseButSize.y;
        inRect.width -= 18f;
        inRect.height = LocalHeight;
        var content = new Rect(0f, 0f, inRect.width, LocalHeight + 28f * rows);
        Widgets.BeginScrollView(outer, ref view.areaScroll, content);
    }

    static void Postfix(Rect inRect, ColonyMapView __state)
    {
        if (__state == null) return;
        var row = new Rect(0f, LocalHeight, inRect.width, 26f);
        foreach (var colony in __state.visible)
        {
            if (colony.View != ColonyView.Allied) continue;
            bool first = true;
            foreach (var area in colony.Data.areaManager.AllAreas)
            {
                if (area is not Area_Allowed) continue;
                if (first)
                {
                    Widgets.LabelEllipses(row, colony.Owner.Name.Colorize(colony.Color));
                    row.y += 28f;
                    first = false;
                }
                if (Mouse.IsOver(row))
                {
                    Widgets.DrawHighlight(row);
                    __state.hoveredArea = area;
                }
                Widgets.DrawBoxSolid(new Rect(row.x, row.y + 3f, 20f, 20f), area.Color);
                Widgets.LabelEllipses(new Rect(row.x + 28f, row.y, row.width - 28f, row.height), area.Label);
                row.y += 28f;
            }
        }
        Widgets.EndScrollView();
    }
}
