using System;
using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PersonalDoors
{
    private static System.Type assignment;
    private static Func<Options> options;

    private sealed class Options : IExposable
    {
        internal bool blockList, animals, mechs;

        public void ExposeData()
        {
            Scribe_Values.Look(ref blockList, "blockList");
            Scribe_Values.Look(ref animals, "animals");
            Scribe_Values.Look(ref mechs, "mechs");
        }
    }

    internal static ModPatches Resolve(Assembly assembly)
    {
        assignment = assembly.GetType("PersonalDoors.AssignedDoorsComp", true);
        if (!typeof(CompAssignableToPawn).IsAssignableFrom(assignment))
            throw new System.InvalidOperationException(assignment.FullName);
        var plan = new ModPatches(assembly, typeof(PersonalDoors));
        plan.Add("PersonalDoors.Patch_Building_Door_PawnCanOpen", "Prefix", "static Boolean(Building_Door,Pawn)", prefix: nameof(Check));
        var type = assembly.GetType("PersonalDoors.PersonalDoorsSettings", true);
        FieldInfo Option(string name) => type.GetField(name) is { IsStatic: true } field && field.FieldType == typeof(bool)
            ? field : throw new MissingFieldException(type.FullName, name);
        var block = Option("useBlockList");
        var animals = Option("allowColonyAnimals");
        var mechs = Option("allowColonyMechanoids");
        options = HostSettings.Register("mpPersonalDoors", () => new Options
        {
            blockList = (bool)block.GetValue(null),
            animals = (bool)animals.GetValue(null),
            mechs = (bool)mechs.GetValue(null)
        }, () => new Options());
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

        var rules = options();
        if (rules.animals && __1.RaceProps.Animal || rules.mechs && __1.RaceProps.IsMechanoid) return false;
        foreach (var comp in __0.AllComps)
            if (assignment.IsInstanceOfType(comp))
            {
                var allowed = ((CompAssignableToPawn)comp).AssignedPawnsForReading;
                __result = allowed.Count == 0 || allowed.Contains(__1) != rules.blockList;
                break;
            }
        return false;
    }
}
