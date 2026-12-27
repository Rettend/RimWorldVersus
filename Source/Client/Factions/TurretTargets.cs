using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Building_TurretGun), nameof(Building_TurretGun.TryFindNewTarget))]
internal static class TurretTargets
{
    static IEnumerable<Building> HostileBuildings(List<Building> buildings, Building_TurretGun turret)
    {
        if (Multiplayer.Client == null || Multiplayer.GameComp?.multifaction != true)
            return buildings;

        var faction = turret.TargSearcher().Thing.Faction;
        return buildings.Where(b => b.HostileTo(faction));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var buildings = AccessTools.Field(typeof(ListerBuildings), nameof(ListerBuildings.allBuildingsColonist));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.LoadsField(buildings))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.Call(typeof(TurretTargets), nameof(HostileBuildings));
            }
        }
    }
}
