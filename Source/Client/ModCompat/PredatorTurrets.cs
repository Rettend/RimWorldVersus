using System.Reflection;
using System;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PredatorTurrets
{
    private static Func<Building_TurretGun, Pawn, float, bool> valid;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(PredatorTurrets));
        const string finder = "TurretPatch.PredatorFinder";
        valid = (Func<Building_TurretGun, Pawn, float, bool>)plan.Method(finder, "IsValidPredatorTarget",
            "static Boolean(Building_TurretGun,Pawn,Single)").CreateDelegate(typeof(Func<Building_TurretGun, Pawn, float, bool>));
        plan.Add(finder, "FindPredatorTarget", "static Pawn(Building_TurretGun,Single)", prefix: nameof(FindTarget));
        return plan;
    }

    private static bool FindTarget(Building_TurretGun __0, float __1, ref Pawn __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = null;
        if (!__0.Spawned || !PlayerRelations.Player(__0.Faction)) return false;

        using var scope = new FactionMapScope(__0.Map, __0.Faction);
        int nearest = int.MaxValue;
        foreach (var pawn in __0.Map.mapPawns.AllPawnsSpawned)
        {
            if (!valid(__0, pawn, __1 * __1)) continue;
            int distance = pawn.Position.DistanceToSquared(__0.Position);
            if (distance > nearest || distance == nearest && pawn.thingIDNumber >= __result.thingIDNumber) continue;
            nearest = distance;
            __result = pawn;
        }
        return false;
    }
}
