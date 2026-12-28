using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static partial class DialogSessions
{
    static void CheckWorldObjects(Assembly game, Assembly mp, object current)
    {
        Type G(string name) => game.GetType("RimWorld.Planet." + name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(G(name));
        var world = Get(current, "worldInt");
        var oldGrid = Get(world, "grid");
        var grid = New("WorldGrid");
        var layer = New("PlanetLayer");
        Set(layer, "layerId", 7);
        var layers = (IDictionary)Activator.CreateInstance(AccessTools.Field(grid.GetType(), "planetLayers").FieldType);
        layers.Add(7, layer);
        Set(grid, "planetLayers", layers);
        Set(world, "grid", grid);
        var tile = Activator.CreateInstance(G("PlanetTile"), [20, 7]);
        var holder = Activator.CreateInstance(G("WorldObjectsHolder"));
        var any = holder.GetType().GetMethod("AnyWorldObjectAt", 0, [tile.GetType()]);
        var at = holder.GetType().GetMethod("WorldObjectAt", 1, [tile.GetType()]).MakeGenericMethod(G("WorldObject"));
        object Call(string method, params object[] args) => AccessTools.Method(holder.GetType(), method).Invoke(holder, args);
        object[] Objects(string method, params object[] args) => ((IEnumerable)Call(method, args)).Cast<object>().ToArray();
        var waypoint = New("RoutePlannerWaypoint");
        var first = New("WorldObject");
        var second = New("WorldObject");
        var def = RuntimeHelpers.GetUninitializedObject(game.GetType("RimWorld.WorldObjectDef", true));
        Set(waypoint, "def", def);
        Set(waypoint, "tile", tile);
        var byDef = holder.GetType().GetMethod("WorldObjectAt", [tile.GetType(), def.GetType()]);
        Set(first, "tile", Activator.CreateInstance(G("PlanetTile"), [21, 7]));
        Set(second, "tile", tile);
        var ticking = AccessTools.Field(M("AsyncTime.AsyncWorldTimeComp"), "tickingWorld");
        var state = AccessTools.Field(game.GetType("Verse.Current"), "programStateInt");
        var before = state.GetValue(null);
        var patch = new Harmony("tests.waypoints");
        try
        {
            state.SetValue(null, Enum.Parse(state.FieldType, "Playing"));
            foreach (var name in new[] { "PostAdd", "PostRemove", "SpawnSetup" })
                patch.Patch(AccessTools.Method(G("WorldObject"), name), prefix: new HarmonyMethod(typeof(DialogSessions), nameof(SkipPatch)));
            foreach (var type in M("Patches.RouteWaypoints").GetNestedTypes(AccessTools.all))
                if (type.IsDefined(typeof(HarmonyPatch))) patch.CreateClassProcessor(type).Patch();
            var ids = RuntimeHelpers.GetUninitializedObject(game.GetType("RimWorld.UniqueIDsManager", true));
            var next = AccessTools.Method(ids.GetType(), "GetNextWorldObjectID");
            patch.CreateClassProcessor(M("Patches.UniqueIdsPatch")).Patch();
            int local = (int)next.Invoke(ids, []);
            Require(local < 0 && (int)Get(ids, "nextWorldObjectID") == 0, "waypoint leaves the global ID untouched");
            Set(waypoint, "ID", local);
            Call("Add", waypoint);
            Require((bool)Call("AnyWorldObjectOnLayer", layer) && byDef.Invoke(holder, [tile, def]) == waypoint &&
                Call("WorldObjectOfDefAt", def, tile) == waypoint, "interface sees waypoint by layer and def");
            ticking.SetValue(null, true);
            Require(!(bool)Call("AnyWorldObjectOnLayer", layer) && byDef.Invoke(holder, [tile, def]) == null &&
                Call("WorldObjectOfDefAt", def, tile) == null && !Objects("AllWorldObjectsOnLayer", layer).Any() &&
                ((IList)Get(holder, "worldObjects")).Count == 0, "waypoint outside the tick and save list");
            ticking.SetValue(null, false);
            Call("Add", first);
            Require((bool)any.Invoke(holder, [tile]) && Objects("ObjectsAt", tile).Single() == waypoint &&
                Objects("get_AllWorldObjects").SequenceEqual([first, waypoint]) && (int)Call("get_WorldObjectsCount") == 2,
                "planner sees its marker");
            ticking.SetValue(null, true);
            Require(!(bool)any.Invoke(holder, [tile]) && !Objects("ObjectsAt", tile).Any() &&
                at.Invoke(holder, [tile]) == null && (int)Call("get_WorldObjectsCount") == 1, "waypoint leaves tile free");
            Require((int)next.Invoke(ids, []) == 0, "the next simulation object gets the same ID");
            Call("Add", second);
            Require((bool)any.Invoke(holder, [tile]) && at.Invoke(holder, [tile]) == second &&
                Objects("ObjectsAt", tile).Single() == second && Objects("get_AllWorldObjects").SequenceEqual([first, second]) &&
                Objects("AllWorldObjectsOnLayer", layer).SequenceEqual([first, second]), "real objects retain order and occupancy");
            ticking.SetValue(null, false);
            Call("Remove", waypoint);
            Require(Objects("get_AllWorldObjects").SequenceEqual([first, second]) && !(bool)Call("Contains", waypoint),
                "removing a marker clears its caches");
            var hash = AccessTools.Method(M("Patches.LocationGenerationInterval"), "LayerHash");
            Require((int)hash.Invoke(null, [layer]) == 7, "location generation uses the saved layer ID");
            var room = RuntimeHelpers.GetUninitializedObject(game.GetType("RimWorld.LayoutRoom", true));
            Set(room, "loadId", 42);
            var key = AccessTools.Method(M("Patches.NarrowHallsPathways"), "RoomKey");
            Require((int)key.Invoke(null, [room]) == 42, "narrow halls use the room load ID");
            Console.WriteLine("WORLD location interval, narrow halls and asymmetric route planner lookups");
        }
        finally
        {
            patch.UnpatchAll(patch.Id);
            ticking.SetValue(null, false);
            state.SetValue(null, before);
            Set(world, "grid", oldGrid);
        }
    }
}