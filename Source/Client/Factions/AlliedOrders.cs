using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityEngine.Rendering;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class AlliedOrders
{
    private readonly Dictionary<(DesignationManager, DesignationDef), Batch> batches = new();
    private DesignationManager viewer;
    private int revision;

    internal void Reset() => batches.Clear();

    internal void Changed(DesignationManager manager)
    {
        if (manager == viewer) revision++;
    }

    internal void Draw(DesignationManager local, ColonyMapView.Colony colony, CellRect view)
    {
        var other = colony.Data.designationManager;
        if (other == local) return;
        viewer = local;
        foreach (var def in DefDatabase<DesignationDef>.AllDefsListForReading)
        {
            var orders = other.designationsByDef[def];
            if (orders.Count == 0) continue;
            if (def.targetType == TargetType.Cell && def.shouldBatchDraw && SystemInfo.supportsInstancing)
            {
                if (!batches.TryGetValue((other, def), out var batch))
                    batches[(other, def)] = batch = new Batch();
                batch.Draw(local, other, def, colony.Color, revision);
                continue;
            }

            foreach (var order in orders)
            {
                var target = order.target;
                if (target.HasThing && (!target.Thing.Spawned || target.Thing.Map != local.map)) continue;
                if (!view.Contains(target.Cell)) continue;
                bool taken = target.HasThing ? local.HasMapDesignationOn(target.Thing) : local.HasMapDesignationAt(target.Cell);
                if (!ColonyViewRules.ShowOrder(colony.View, taken)) continue;
                Graphics.DrawMesh(MeshPool.plane10, order.DrawLoc(), Quaternion.identity, OrderColor.Tint(def.iconMat, colony.Color), 0);
            }
        }
    }

    private sealed class Batch
    {
        private const int Size = 1023;
        private readonly List<Matrix4x4[]> filtered = new();
        private DesignationManager viewer;
        private int version;
        private int count;

        internal void Draw(DesignationManager local, DesignationManager other, DesignationDef def, Color color, int revision)
        {
            var orders = other.designationsByDef[def];
            var matrices = other.cellDesignationDrawMatricies[def];
            if (viewer != local || version != revision || other.designationMatriciesDirty[def])
            {
                viewer = local;
                version = revision;
                other.CalculateCellDesignationDrawMatricies(def);
                count = orders.Count;
                for (int i = 0; i < orders.Count; i++)
                {
                    if (!local.HasMapDesignationAt(orders[i].target.Cell)) continue;
                    count = Filter(local, orders, matrices);
                    break;
                }
            }
            if (count == 0) return;
            if (count != orders.Count) matrices = filtered;
            var material = OrderColor.Tint(def.iconMat, color);
            material.enableInstancing = true;
            for (int i = 0; i * Size < count; i++)
                Graphics.DrawMeshInstanced(MeshPool.plane10, 0, material, matrices[i], Mathf.Min(Size, count - i * Size),
                    local.tmpPropertyBlock, ShadowCastingMode.Off, true, 0);
        }

        private int Filter(DesignationManager local, List<Designation> orders, List<Matrix4x4[]> matrices)
        {
            int kept = 0;
            for (int i = 0; i < orders.Count; i++)
            {
                if (local.HasMapDesignationAt(orders[i].target.Cell)) continue;
                if (kept == filtered.Count * Size) filtered.Add(new Matrix4x4[Size]);
                filtered[kept / Size][kept % Size] = matrices[i / Size][i % Size];
                kept++;
            }
            return kept;
        }
    }
}

[HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.DirtyCellDesignationsCache))]
static class InvalidateAlliedOrders
{
    static void Postfix(DesignationManager __instance, DesignationDef def)
    {
        if (def.targetType == TargetType.Cell && PlayerRelations.Active && __instance.map.MpComp() is { } comp)
            comp.colonyView.orders.Changed(__instance);
    }
}

[HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.DrawDesignations))]
static class DrawAlliedOrders
{
    static void Postfix(DesignationManager __instance)
    {
        if (!PlayerRelations.Active || __instance.map.MpComp() is not { } comp) return;
        var view = comp.colonyView;
        var rect = Find.CameraDriver.CurrentViewRect.ExpandedBy(3);
        foreach (var colony in view.visible)
            if (colony.View == ColonyView.Allied)
                view.orders.Draw(__instance, colony, rect);
    }
}
