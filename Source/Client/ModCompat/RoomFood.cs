using System;
using System.Linq;
using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class RoomFood
{
    private static Func<ModSettings> settings;
    private static FieldInfo distance;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(RoomFood));
        var type = assembly.GetType("Room_Food.Settings", true);
        distance = type.GetField("maxDistanceToTable");
        if (distance?.FieldType != typeof(int)) throw new MissingFieldException(type.FullName, "maxDistanceToTable");
        plan.Add("Room_Food.FoodFinder", "FindRoomFood", "static Thing(Thing,Pawn,IntVec3,TraverseParms,Single,Predicate`1)",
            prefix: nameof(PreferRoom));
        settings = HostSettings.Register("mpRoomFood", type);
        return plan;
    }

    private static bool PreferRoom(Thing __0, Pawn __1, IntVec3 __2, TraverseParms __3, float __4,
        Predicate<Thing> __5, ref Thing __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = null;
        var eater = __1;
        var getter = __3.pawn ?? eater;
        if (!getter.Spawned || getter.Map != eater.Map || !PlayerRelations.Player(getter.Faction) ||
            !eater.RaceProps.Humanlike) return false;

        var map = getter.Map;
        using var scope = new FactionMapScope(map, getter.Faction);
        if (!getter.IsFreeColonist) return false;

        const ThingRequestGroup food = ThingRequestGroup.FoodSourceNotPlantOrTree;
        bool DiningTable(Thing t) => t is Building && t.def.surfaceType == SurfaceType.Eat &&
            ColonyStock.Available(t) && t.Position.GetDangerFor(getter, map) == Danger.None &&
            t.GetRoom() is { IsHuge: false, IsPrisonCell: false } &&
            t.GetDistrict()?.Regions.Any(r => r.ListerThings.ThingsInGroup(food).Any(ColonyStock.Available)) == true;

        District district;
        if (getter == eater)
        {
            float radius = (int)distance.GetValue(settings());
            if (__0 != null) radius = Math.Max(radius, (__2 - __0.Position).LengthHorizontal);
            district = GenClosest.ClosestThingReachable(__2, map, ThingRequest.ForGroup(ThingRequestGroup.BuildingArtificial),
                PathEndMode.OnCell, __3, radius, DiningTable)?.GetDistrict();
        }
        else district = eater.GetDistrict();

        if (district?.Room is not { IsHuge: false }) return false;
        var candidates = district.Regions.SelectMany(r => r.ListerThings.ThingsInGroup(food)).OrderBy(t => t.thingIDNumber);
        __result = GenClosest.ClosestThing_Global(eater.Position, candidates, __4,
            t => ColonyStock.Available(t) && (__5 == null || __5(t)) &&
                map.reachability.CanReach(__2, t, PathEndMode.ClosestTouch, __3),
            t => FoodUtility.FoodOptimality(eater, t, FoodUtility.GetFinalIngestibleDef(t), (__2 - t.Position).LengthManhattan));
        return false;
    }
}
