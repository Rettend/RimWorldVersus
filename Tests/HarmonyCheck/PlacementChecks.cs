using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class PlacementChecks
{
    static string reason;
    static int removals;
    static object selectedItem;

    static IEnumerable<CodeInstruction> Selected(MethodBase __originalMethod, IEnumerable<CodeInstruction> _)
    {
        yield return CodeInstruction.LoadField(typeof(PlacementChecks), nameof(selectedItem));
        yield return new CodeInstruction(OpCodes.Castclass, ((MethodInfo)__originalMethod).ReturnType);
        yield return new CodeInstruction(OpCodes.Ret);
    }

    static bool Remove()
    {
        removals++;
        return false;
    }

    static bool Translate(string __0)
    {
        reason = __0;
        return false;
    }

    // The test map is revealed and has no DLC monuments. Avoid Unity fog memory and the local mod profile.
    static IEnumerable<CodeInstruction> MapConditions(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var code in instructions)
        {
            if (code.operand is MethodInfo { Name: "Fogged" })
            {
                yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(code);
                yield return new CodeInstruction(OpCodes.Pop);
                yield return new CodeInstruction(OpCodes.Ldc_I4_0);
            }
            else if (code.operand is MethodInfo { Name: "get_RoyaltyActive" })
                yield return new CodeInstruction(OpCodes.Ldc_I4_0).MoveLabelsFrom(code);
            else yield return code;
        }
    }

    internal static void Check(Assembly game, Assembly mp, object map, object actor, object other)
    {
        Type G(string name) => game.GetType(name, true);
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(G(name));
        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        object Cell(int x, int z) => Activator.CreateInstance(G("Verse.IntVec3"), [x, 0, z]);
        object Size(int x, int z) => Activator.CreateInstance(G("Verse.IntVec2"), [x, z]);
        object Def(string category)
        {
            var def = New("Verse.ThingDef");
            Set(def, "category", Enum.Parse(G("Verse.ThingCategory"), category));
            Set(def, "size", Size(1, 1));
            Set(def, "destroyable", true);
            Set(def, "comps", Activator.CreateInstance(AccessTools.Field(def.GetType(), "comps").FieldType));
            if (category == "Building")
            {
                var props = New("RimWorld.BuildingProperties");
                Set(props, "isEdifice", true);
                Set(def, "building", props);
            }
            return def;
        }

        var info = New("Verse.MapInfo");
        Set(info, "sizeInt", Activator.CreateInstance(G("Verse.IntVec3"), [9, 1, 9]));
        Set(info, "isPocketMap", true);
        Set(map, "info", info);
        Set(map, "cellIndices", Activator.CreateInstance(G("Verse.CellIndices"), [9, 9]));
        var grid = Activator.CreateInstance(G("Verse.ThingGrid"), [map]);
        Set(map, "thingGrid", grid);
        var center = Cell(4, 4);
        var north = Activator.CreateInstance(G("Verse.Rot4"), [0]);
        var east = Activator.CreateInstance(G("Verse.Rot4"), [1]);
        var plan = New("RimWorld.Blueprint_Build");
        var wall = Def("Building");
        var old = Def("Ethereal");
        Set(old, "entityDefToBuild", wall);
        Set(wall, "blueprintDef", old);
        Set(plan, "def", old);
        Set(plan, "positionInt", center);
        Set(plan, "rotationInt", north);
        Set(plan, "mapIndexOrState", (sbyte)0);
        var list = (IList)AccessTools.Method(grid.GetType(), "ThingsListAt").Invoke(grid, [center]);
        list.Add(plan);
        var table = Def("Building");
        Set(table, "size", Size(3, 1));
        var trap = Def("Building");
        Set(trap, "placeWorkers", new List<Type> { G("RimWorld.PlaceWorker_NeverAdjacentTrap") });
        var props = AccessTools.Field(wall.GetType(), "building").GetValue(wall);
        Set(props, "isTrap", true);
        var replacement = Def("Building");
        var replacementPlan = Def("Ethereal");
        Set(replacementPlan, "entityDefToBuild", replacement);
        Set(replacement, "blueprintDef", replacementPlan);
        foreach (var def in new[] { old, wall, replacement, replacementPlan })
            Set(def, "replaceTags", new List<string> { "Wall" });

        var solid = New("Verse.Building");
        Set(solid, "def", wall);
        Set(solid, "factionInt", actor);
        Set(wall, "stuffCategories", Activator.CreateInstance(AccessTools.Field(wall.GetType(), "stuffCategories").FieldType));
        ((IList)AccessTools.Field(wall.GetType(), "stuffCategories").GetValue(wall)).Add(New("RimWorld.StuffCategoryDef"));
        var wood = Def("Item");
        var stone = Def("Item");
        Set(solid, "stuffInt", wood);
        Set(plan, "stuffToUse", stone);
        var over = AccessTools.Method(G("RimWorld.GenConstruct"), "CanPlaceBlueprintOver");
        if (!(bool)over.Invoke(null, [wall, wall, stone, wood]) ||
            (bool)over.Invoke(null, [wall, wall, null, null]) ||
            !(bool)over.Invoke(null, [replacement, wall, null, null]))
            throw new Exception("Unexpected native material or replacement-tag behavior");
        var frame = New("RimWorld.Frame");
        var frameDef = Def("Building");
        Set(frameDef, "entityDefToBuild", wall);
        Set(frameDef, "isFrameInt", true);
        Set(frameDef, "useHitPoints", true);
        Set(frameDef, "replaceTags", new List<string> { "Wall" });
        Set(frame, "def", frameDef);
        var place = AccessTools.Method(G("RimWorld.GenConstruct"), "CanPlaceBlueprintAt_NewTemp");
        var spawn = G("Verse.GenSpawn");
        var blocker = AccessTools.Method(G("Verse.GenPlace"), "HaulPlaceBlockerIn");
        var wipe = AccessTools.Method(spawn, "WipeExistingThings");
        var refund = AccessTools.Method(spawn, "WipeAndRefundExistingThings");
        var vanish = Enum.Parse(G("Verse.DestroyMode"), "Vanish");
        void Wipe(object def, bool expected)
        {
            removals = 0;
            wipe.Invoke(null, [center, north, def, map, vanish]);
            if (removals != (expected ? 1 : 0)) throw new Exception("Wipe chose the wrong plan");
            removals = 0;
            refund.Invoke(null, [center, north, def, map, false]);
            if (removals != (expected ? 1 : 0)) throw new Exception("Refund chose the wrong plan");
        }
        void Relation(string kind) => AccessTools.Method(Client("Factions.RelationOffers"), "Set").Invoke(null,
            [actor, other, Enum.Parse(G("RimWorld.FactionRelationKind"), kind)]);
        void Expect(object def, object at, object rot, string rejection)
        {
            reason = null;
            var result = place.Invoke(null, [def, at, rot, map, false, null, null, null, false, false, false, null]);
            bool accepted = (bool)AccessTools.PropertyGetter(result.GetType(), "Accepted").Invoke(result, []);
            if (accepted != (rejection == null) || reason != rejection)
                throw new Exception($"Placement expected {rejection ?? "success"}, got {reason ?? "success"}");
        }
        var harmony = new Harmony("versus.checks.nativePlacement");
        try
        {
            harmony.Patch(place, transpiler: new HarmonyMethod(typeof(PlacementChecks), nameof(MapConditions)));
            foreach (var method in new[] { AccessTools.DeclaredMethod(G("Verse.ThingWithComps"), "Destroy"), AccessTools.Method(spawn, "Refund") })
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(PlacementChecks), nameof(Remove)));
            foreach (var name in new[] { "CanPlaceBlueprintAtPatch", "PlacementThings", "SpawningWipesBlueprintPatch",
                         "WipeExistingThingsPatch", "WipeAndRefundExistingThingsPatch", "HaulPlaceBlockerInPatch", "KeepFailedFrameGlow" })
                harmony.CreateClassProcessor(Client(name)).Patch();
            foreach (var method in new[] { AccessTools.Method(G("Verse.Translator"), "Translate", [typeof(string)]),
                         AccessTools.Method(G("Verse.TranslatorFormattedStringExtensions"), "Translate",
                             [typeof(string), G("Verse.NamedArgument"), G("Verse.NamedArgument")]) })
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(PlacementChecks), nameof(Translate)));
            foreach (var kind in new[] { "Own", "Ally", "Neutral", "Hostile" })
            {
                Set(plan, "factionInt", kind == "Own" ? actor : other);
                if (kind != "Own") Relation(kind);
                bool visible = kind == "Own" || kind == "Ally";
                Expect(wall, center, north, visible ? "IdenticalBlueprintExists" : null);
                Expect(wall, center, east, visible ? "SpaceAlreadyOccupied" : null);
                Expect(table, Cell(3, 4), north, visible ? "SpaceAlreadyOccupied" : null);
                Expect(table, Cell(3, 4), east, null);
                Expect(trap, Cell(5, 5), north, visible ? "CannotPlaceAdjacentTrap" : null);
                Expect(replacement, center, north, null);
                Set(wall, "hasInteractionCell", true);
                Set(wall, "interactionCellOffset", Cell(1, 0));
                Expect(wall, Cell(5, 4), north, visible ? "WouldBlockInteractionSpot" : null);
                Set(wall, "hasInteractionCell", false);
                var context = Client("SpawningBlueprint");
                foreach (var pending in new[] { replacementPlan, old })
                {
                    Set(plan, "def", pending);
                    object[] args = [solid, true, null];
                    AccessTools.Method(context, "Prefix").Invoke(null, args);
                    try { Wipe(wall, false); }
                    finally { AccessTools.Method(context, "Finalizer").Invoke(null, [args[2]]); }
                    Wipe(wall, true);
                }
                list[0] = frame;
                Set(frame, "factionInt", kind == "Own" ? actor : other);
                Expect(replacement, center, north, visible ? null : "SpaceAlreadyOccupied");
                var tool = New("RimWorld.Designator_Build");
                Set(tool, "entDef", replacement);
                if ((bool)AccessTools.Method(Client("ProtectFrameReplacement"), "Prefix")
                    .Invoke(null, [tool, center]) != visible)
                    throw new Exception($"Wrong replay protection for replacement frame: {kind}");
                list[0] = plan;
                Wipe(replacementPlan, visible);
                Wipe(replacement, true);
                Wipe(wall, true);
                if (blocker.Invoke(null, [null, center, map, true]) != (visible ? plan : null))
                    throw new Exception($"Wrong hauling blocker: {kind}");
            }
            var install = New("RimWorld.Blueprint_Install");
            var item = New("RimWorld.MinifiedThing");
            Set(install, "miniToInstall", item);
            Set(install, "factionInt", actor);
            var contents = Activator.CreateInstance(G("Verse.ThingOwner`1").MakeGenericType(G("Verse.Thing")), [item]);
            ((IList)AccessTools.Field(contents.GetType(), "innerList").GetValue(contents)).Add(solid);
            Set(item, "innerContainer", contents);
            var groups = (Array)AccessTools.Field(G("Verse.ListerThings"), "listsByGroup")
                .GetValue(AccessTools.Field(G("Verse.Map"), "listerThings").GetValue(map));
            var plans = (IList)Activator.CreateInstance(groups.GetType().GetElementType());
            plans.Add(install);
            int index = Convert.ToInt32(Enum.Parse(G("Verse.ThingRequestGroup"), "Blueprint"));
            groups.SetValue(plans, index);
            var haul = AccessTools.Field(G("RimWorld.JobDefOf"), "HaulToContainer");
            var previous = haul.GetValue(null);
            var job = New("Verse.AI.Job");
            Set(job, "targetB", Activator.CreateInstance(G("Verse.LocalTargetInfo"), [install]));
            var work = Client("Factions.BuildingWork");
            var oldLister = AccessTools.Field(map.GetType(), "listerBuildings").GetValue(map);
            var defs = (IList)AccessTools.PropertyGetter(G("Verse.DefDatabase`1").MakeGenericType(G("Verse.DesignationDef")),
                "AllDefsListForReading").Invoke(null, []);
            var placeholder = New("Verse.DesignationDef");
            Set(placeholder, "index", (ushort)defs.Count);
            defs.Add(placeholder);
            try
            {
                Set(map, "designationManager", Activator.CreateInstance(G("Verse.DesignationManager"), [map]));
                haul.SetValue(null, New("Verse.JobDef"));
                Set(job, "def", haul.GetValue(null));
                selectedItem = item;
                harmony.Patch(AccessTools.PropertyGetter(G("RimWorld.Designator_Install"), "MiniToInstallOrBuildingToReinstall"),
                    transpiler: new HarmonyMethod(typeof(PlacementChecks), nameof(Selected)));
                var designator = New("RimWorld.Designator_Install");
                var lister = New("Verse.ListerBuildings");
                var field = AccessTools.Field(lister.GetType(), "reinstallationMap");
                field.SetValue(lister, Activator.CreateInstance(field.FieldType));
                Set(map, "listerBuildings", lister);
                var edit = AccessTools.Method(Client("OpponentBlueprintReinstallEditPatch"), "Prefix");
                var canPlace = AccessTools.Method(Client("OpponentBlueprintReinstallAcceptancePatch"), "Prefix");
                AccessTools.Method(Client("Factions.ItemOwnership"), "Record").Invoke(null, [item, other]);
                foreach (var kind in new[] { "Ally", "Neutral", "Hostile" })
                {
                    Relation(kind);
                    if ((bool)canPlace.Invoke(null, [designator, null]) != (kind == "Ally") ||
                        (bool)edit.Invoke(null, [designator]) != (kind == "Ally"))
                        throw new Exception($"Stale install command allowed for {kind} minified source");
                }
                foreach (var owner in new[] { actor, other })
                {
                    Set(solid, "factionInt", owner == actor ? other : actor);
                    AccessTools.Method(Client("Factions.ItemOwnership"), "Record").Invoke(null, [item, owner]);
                    bool allowed = (bool)AccessTools.Method(work, "Allowed").Invoke(null, [map, actor, job]);
                    removals = 0;
                    AccessTools.Method(work, "Separate").Invoke(null, [map, actor, other]);
                    if (allowed != (owner == actor) || removals != (owner == actor ? 0 : 1))
                        throw new Exception("Install job or separation used the old inner faction");
                }
            }
            finally
            {
                selectedItem = null;
                Set(map, "listerBuildings", oldLister);
                defs.Remove(placeholder);
                groups.SetValue(null, index);
                haul.SetValue(null, previous);
                Set(map, "designationManager", null);
            }
            Console.WriteLine("ALLIES native placement, identical plans, rotation, traps, interaction cells, wipes, hauling and install ownership");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Relation("Ally");
        }
    }
}
