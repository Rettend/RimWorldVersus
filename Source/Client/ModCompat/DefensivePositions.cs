using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class DefensivePositions
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "DefensivePositions.";
        var plan = new ModPatches(assembly, typeof(DefensivePositions));
        // Positions and selection groups are local hotkeys. Orders and drafting already sync in Versus.
        foreach (var component in new[] { "DefensivePositionsMapComponent", "DefensivePositionsWorldComponent" })
            plan.Add(root + component, "ExposeData", "Void()", nameof(SinglePlayer));
        plan.Add(root + "JobDriver_DraftToPosition", "TryFindMannableGunAtPosition",
            "static CompMannable(Pawn,IntVec3)", postfix: nameof(OwnGun));
        plan.Add(root + "DraftController_GetGizmos_Patch", "InsertDefensivePositionGizmo",
            "static Void(Pawn_DraftController,IEnumerable`1&)", nameof(Owned));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Owned(Pawn_DraftController __0) => SinglePlayer() || __0.pawn.Faction == Multiplayer.RealPlayerFaction;

    private static void OwnGun(Pawn __0, ref CompMannable __result)
    {
        if (!SinglePlayer() && __result?.parent.Faction != __0.Faction) __result = null;
    }
}
