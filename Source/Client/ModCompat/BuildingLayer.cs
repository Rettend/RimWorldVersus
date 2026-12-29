using System.Reflection;
using System;
using System.Collections.Generic;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class BuildingLayer
{
    private readonly FieldInfo toggle;

    internal BuildingLayer(ModPatches plan, Assembly assembly, string type, string field)
    {
        toggle = assembly.GetType(type, true).GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (toggle?.FieldType.FullName != "System.Boolean") throw new MissingFieldException(type, field);
        plan.Add(type, "CompGetGizmosExtra", "IEnumerable`1()", postfix: "Wire");
    }

    internal void Initialize(ThingComp comp)
    {
        if (Multiplayer.Client != null && toggle.DeclaringType.IsInstanceOfType(comp)) toggle.SetValue(comp, true);
    }

    internal IEnumerable<Gizmo> Commands(ThingComp comp, IEnumerable<Gizmo> commands, Action<ThingWithComps, bool> send)
    {
        foreach (var gizmo in commands)
        {
            if (gizmo is Command_Toggle button)
            {
                if (!BuildingAccess.Editable(comp.parent, Multiplayer.RealPlayerFaction)) continue;
                button.toggleAction = () => send(comp.parent, !button.isActive());
            }
            yield return gizmo;
        }
    }

    internal void Set(ThingWithComps building, bool value)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || building?.Spawned != true || !BuildingAccess.Editable(building, actor)) return;
        foreach (var comp in building.AllComps)
            if (toggle.DeclaringType.IsInstanceOfType(comp))
            {
                toggle.SetValue(comp, value);
                building.Map.mapDrawer.MapMeshDirty(building.Position, MapMeshFlagDefOf.Things);
                return;
            }
    }
}
