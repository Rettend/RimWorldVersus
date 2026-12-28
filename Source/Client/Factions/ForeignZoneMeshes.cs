using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class ForeignZoneMeshes
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(SectionLayer_Zones), nameof(SectionLayer_Zones.Regenerate));
        yield return AccessTools.Method(typeof(SectionLayer_Plans), nameof(SectionLayer_Plans.Regenerate));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var finalize = AccessTools.Method(typeof(MapDrawLayer), nameof(MapDrawLayer.FinalizeMesh));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(finalize))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.Call(typeof(ForeignZoneMeshes), nameof(Append));
            }
            yield return instruction;
        }
    }

    static void Append(SectionLayer layer)
    {
        if (!PlayerRelations.Active || layer.Map.MpComp() is not { } comp) return;
        bool plans = layer is SectionLayer_Plans;
        float y = (plans ? AltitudeLayer.MetaOverlays : AltitudeLayer.Zone).AltitudeFor();
        foreach (var colony in comp.colonyView.visible)
        {
            foreach (var cell in layer.section.CellRect)
            {
                Material material;
                if (plans)
                {
                    if (layer.Map.planManager.PlanAt(cell) is { Hidden: false } ||
                        colony.Data.planManager.PlanAt(cell) is not { Hidden: false } plan) continue;
                    material = colony.View == ColonyView.Allied ? OrderColor.Tint(plan.Material, colony.Color) : plan.Material;
                }
                else
                {
                    if (colony.Data.zoneManager.ZoneAt(cell) is not { Hidden: false } zone) continue;
                    material = zone.Material;
                }
                var mesh = layer.GetSubMesh(material);
                int start = mesh.verts.Count;
                mesh.verts.Add(new Vector3(cell.x, y, cell.z));
                mesh.verts.Add(new Vector3(cell.x, y, cell.z + 1));
                mesh.verts.Add(new Vector3(cell.x + 1, y, cell.z + 1));
                mesh.verts.Add(new Vector3(cell.x + 1, y, cell.z));
                if (plans)
                {
                    mesh.uvs.Add(Vector2.zero);
                    mesh.uvs.Add(Vector2.up);
                    mesh.uvs.Add(Vector2.one);
                    mesh.uvs.Add(Vector2.right);
                }
                mesh.tris.Add(start);
                mesh.tris.Add(start + 1);
                mesh.tris.Add(start + 2);
                mesh.tris.Add(start);
                mesh.tris.Add(start + 2);
                mesh.tris.Add(start + 3);
            }
        }
    }
}
