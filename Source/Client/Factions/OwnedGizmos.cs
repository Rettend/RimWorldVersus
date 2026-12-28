using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(GizmoGridDrawer), nameof(GizmoGridDrawer.DrawGizmoGridFor))]
static class OwnedGizmos
{
    static readonly Dictionary<Faction, bool> living = new();
    static int frame = -1;

    static bool Living(Faction faction)
    {
        if (!PlayerRelations.Player(faction)) return false;
        if (!living.TryGetValue(faction, out var active))
            living[faction] = active = PlayerRelations.Participating(faction);
        return active;
    }

    static IEnumerable<Gizmo> Get(ISelectable selected)
    {
        if (selected is Zone zone && ForeignZones.Foreign(zone)) return ForeignZones.Settings(zone);
        if (!PlayerRelations.Active || selected is not Thing thing) return selected.GetGizmos();
        var actor = Faction.OfPlayer;
        var owner = CommandTarget.Owner(thing);
        if (!PlayerRelations.Pair(actor, owner)) return selected.GetGizmos();
        if (frame != Time.frameCount)
        {
            frame = Time.frameCount;
            living.Clear();
        }
        if (!Living(owner)) return selected.GetGizmos();

        if (thing is Pawn && actor != thing.Faction && Living(actor) && Living(thing.Faction))
            return new Gizmo[] { RelationMenu.Command(thing.Faction) };
        return Array.Empty<Gizmo>();
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(ISelectable), nameof(ISelectable.GetGizmos));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(original))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(OwnedGizmos), nameof(Get));
            }
            yield return instruction;
        }
    }
}
