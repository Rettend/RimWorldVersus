using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class MealsOnWheels
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(MealsOnWheels));
        plan.Add("Meals_On_Wheels.FoodGrabbing", "Postfix",
            "static Void(Boolean&,Pawn,Pawn,Thing&,ThingDef&,Boolean,Boolean,Boolean)", nameof(SameColony),
            change: il => ModPatches.Replace(il, OpCodes.Call, "Verse.ModsConfig.get_OdysseyActive", 1,
                AccessTools.Method(typeof(MealsOnWheels), nameof(SearchShuttles))));
        return plan;
    }

    private static bool SameColony(Pawn __1, Pawn __2) => Multiplayer.Client == null ||
        __2 is { Spawned: true } && __1?.Map == __2.Map && PlayerRelations.Player(__2.Faction) &&
        __1.Faction == __2.Faction && RimWorld.Faction.OfPlayer == __2.Faction;

    // The shuttle fallback drops a stack during a food query, even from a tooltip.
    private static bool SearchShuttles() => Multiplayer.Client == null && ModsConfig.OdysseyActive;
}
