using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PersonalDoors
{
    private static System.Type assignment;

    internal static ModPatches Resolve(Assembly assembly)
    {
        assignment = assembly.GetType("PersonalDoors.AssignedDoorsComp", true);
        if (!typeof(CompAssignableToPawn).IsAssignableFrom(assignment))
            throw new System.InvalidOperationException(assignment.FullName);
        var plan = new ModPatches(assembly, typeof(PersonalDoors));
        plan.Add("PersonalDoors.Patch_Building_Door_PawnCanOpen", "Prefix", "static Boolean(Building_Door,Pawn)", prefix: nameof(Check));
        return plan;
    }

    internal static bool IsDoorList(CompAssignableToPawn comp) =>
        comp.GetType() == assignment && comp.parent is Building_Door { Spawned: true };

    private static bool Check(Building_Door __0, Pawn __1, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = true;
        if (!__0.Spawned || !PlayerRelations.Player(__0.Faction) || __1.Faction != __0.Faction ||
            __1.RaceProps.IsAnomalyEntity || AlliedDoors.NativePassage(__0, __1)) return false;

        foreach (var comp in __0.AllComps)
            if (assignment.IsInstanceOfType(comp))
            {
                var allowed = ((CompAssignableToPawn)comp).AssignedPawnsForReading;
                __result = allowed.Count == 0 || allowed.Contains(__1);
                break;
            }
        return false;
    }
}
