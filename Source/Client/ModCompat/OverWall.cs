using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class OverWall
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(OverWall));
        const string root = "OverWallCoolerVent.Patch_Wide";
        plan.Method(root + "Cooler_TickRare", "Prefix", "static Boolean(Building_Cooler)");
        foreach (var type in new[] { "Cooler", "Vent" })
            plan.Add(root + type + "_AllowsPlacing", "Prefix", "static Boolean(BuildableDef,IntVec3,Rot4,Map,AcceptanceReport&)",
                prefix: nameof(Place));
        plan.Add(root + "Cooler_AllowsPlacing", "SideIsFree", "static Boolean(CellRect,Rot4,Map)",
            change: il => ModPatches.Replace(il, OpCodes.Call, "Verse.GridsUtility.GetThingList", 1,
                AccessTools.Method(typeof(OverWall), nameof(VisibleThings))));
        plan.Native(typeof(Designator_Build), nameof(Designator_Build.DesignateSingleCell), prefix: nameof(Build));
        return plan;
    }

    private static List<Thing> VisibleThings(IntVec3 cell, Map map) => PlacementThings.Visible(cell.GetThingList(map));

    private static bool Place(BuildableDef __0, IntVec3 __1, Rot4 __2, Map __3, ref AcceptanceReport __4, ref bool __result)
    {
        if (Allowed(__0, __1, __2, __3)) return true;
        __4 = false;
        __result = false;
        return false;
    }

    private static bool Build(Designator_Build __instance, IntVec3 __0) => __instance.eyedropMode ||
        Allowed(__instance.entDef, __0, __instance.placingRot, __instance.Map);

    private static bool Allowed(BuildableDef def, IntVec3 center, Rot4 rotation, Map map)
    {
        if (Multiplayer.Client == null || def?.defName is not ("Cooler_Over" or "Cooler_Over2W" or "Vent_Over" or "Vent_Over2W"))
            return true;
        var actor = TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer;
        if (!PlayerRelations.Player(actor)) return false;
        foreach (var cell in GenAdj.OccupiedRect(center, rotation, def.Size))
        {
            if (!cell.InBounds(map)) return false;
            foreach (var thing in cell.GetThingList(map))
                if (thing is Building && !CanPlaceBlueprintAtPatch.HiddenPlan(thing) && PlayerRelations.Pair(thing.Faction, actor) &&
                    !BuildingAccess.Shared(thing, actor)) return false;
        }
        return true;
    }
}
