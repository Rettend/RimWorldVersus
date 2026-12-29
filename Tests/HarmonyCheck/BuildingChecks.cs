using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class BuildingChecks
{
    internal static void Copy(Assembly game, Assembly mp, Assembly common)
    {
        var patches = mp.GetType("Multiplayer.Client.DesignatorPatches", true);
        var write = AccessTools.Method(patches, "WriteAppearance");
        var read = AccessTools.Method(patches, "ReadAppearance");
        object Build() => RuntimeHelpers.GetUninitializedObject(game.GetType("RimWorld.Designator_Build", true));
        var styleType = game.GetType("Verse.ThingStyleDef", true);
        var style = RuntimeHelpers.GetUninitializedObject(styleType);
        const ushort hash = 49211;
        AccessTools.Field(styleType, "shortHash").SetValue(style, hash);
        var defs = game.GetType("Verse.DefDatabase`1").MakeGenericType(styleType);
        var db = (System.Collections.IDictionary)AccessTools.Field(defs, "defsByShortHash").GetValue(null);
        db.Add(hash, style);
        try
        {
            var color = Activator.CreateInstance(game.GetType("Verse.ColorInt"), [63, 135, 250, 255]);
            foreach (var (overridden, appearance, glow) in new[]
                     { (false, null, null), (true, style, color), (false, null, color), (true, null, null) })
            {
                var original = Build();
                var copy = Build();
                var flag = AccessTools.Field(original.GetType(), "styleOverridden");
                var def = AccessTools.Field(original.GetType(), "styleDef");
                var light = AccessTools.Field(original.GetType(), "glowerColorOverride");
                flag.SetValue(original, overridden);
                def.SetValue(original, appearance);
                light.SetValue(original, glow);
                var writer = Activator.CreateInstance(common.GetType("Multiplayer.Common.ByteWriter"), [0]);
                write.Invoke(null, [writer, original]);
                var bytes = (byte[])AccessTools.Method(writer.GetType(), "ToArray").Invoke(writer, []);
                var reader = Activator.CreateInstance(common.GetType("Multiplayer.Common.ByteReader"), [bytes]);
                read.Invoke(null, [reader, copy]);
                if ((bool)flag.GetValue(copy) != overridden || def.GetValue(copy) != appearance ||
                    !Equals(light.GetValue(copy), glow) || (int)AccessTools.PropertyGetter(reader.GetType(), "Left").Invoke(reader, []) != 0 ||
                    !overridden && glow == null && bytes.Length != 0)
                    throw new Exception("Copied appearance changed in transit");
            }
            Console.WriteLine("ALLIES copy style, explicit default, color and legacy build orders");
        }
        finally { db.Remove(hash); }
    }

    // The native draft/mech check reads the live DLC configuration. Use an ordinary undrafted worker.
    static bool CaresAboutForbidden(ref bool __result)
    {
        __result = true;
        return false;
    }

    internal static void Forbidden(Assembly game, Assembly mp, object state, object manager, object map,
        object comp, object actor, object owner)
    {
        Type G(string name) => game.GetType(name, true);
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(G(name));
        FieldInfo Field(object obj, string name) => AccessTools.Field(obj.GetType(), name);
        void Set(object obj, string name, object value) => Field(obj, name).SetValue(obj, value);
        object Init(object obj, string name)
        {
            var value = RuntimeHelpers.GetUninitializedObject(Field(obj, name).FieldType);
            Set(obj, name, value);
            return value;
        }
        object Call(string type, string name, params object[] args) =>
            AccessTools.Method(Client(type), name).Invoke(null, args);
        void Relation(string kind) => Call("Factions.RelationOffers", "Set", actor, owner,
            Enum.Parse(G("RimWorld.FactionRelationKind"), kind));
        var permissions = (System.Collections.IDictionary)Field(comp, "customFactionData").GetValue(comp);
        permissions.Add(1, Call("CustomFactionMapData", "New", 1, map));
        permissions.Add(2, Call("CustomFactionMapData", "New", 2, map));
        var colonist = New("Verse.Pawn");
        Set(colonist, "mapIndexOrState", (sbyte)0);
        Set(colonist, "factionInt", actor);
        Set(Init(Init(colonist, "def"), "race"), "intelligence", Enum.Parse(G("Verse.Intelligence"), "Humanlike"));
        Init(colonist, "health");
        Init(Init(colonist, "mindState"), "mentalStateHandler");
        var lords = Init(map, "lordManager");
        Set(lords, "lords", Activator.CreateInstance(Field(lords, "lords").FieldType));
        var check = AccessTools.Method(G("RimWorld.ForbidUtility"), "IsForbidden", [G("Verse.Thing"), G("Verse.Pawn")]);
        var oldViewer = Field(state, "myFaction").GetValue(state);
        var harmony = new Harmony("versus.checks.buildingPermissions");
        try
        {
            harmony.Patch(AccessTools.Method(G("RimWorld.ForbidUtility"), "CaresAboutForbidden"),
                prefix: new HarmonyMethod(typeof(BuildingChecks), nameof(CaresAboutForbidden)));
            harmony.CreateClassProcessor(Client("IsForbiddenPatch")).Patch();
            harmony.CreateClassProcessor(Client("GetForbidPatch")).Patch();
            var getter = AccessTools.PropertyGetter(G("RimWorld.CompForbiddable"), "Forbidden");
            foreach (var type in new[] { "RimWorld.Blueprint_Build", "RimWorld.Blueprint_Install", "RimWorld.Frame",
                         "Verse.Building", "RimWorld.Building_Door" })
            {
                var target = New(type);
                var def = Init(target, "def");
                Set(def, "category", Enum.Parse(G("Verse.ThingCategory"), type.Contains("Blueprint") ? "Ethereal" : "Building"));
                Set(target, "mapIndexOrState", (sbyte)0);
                Set(target, "factionInt", owner);
                var toggle = Init(target, "compForbiddable");
                Set(toggle, "parent", target);
                void Verify(object viewer, bool forbidden, bool overlay)
                {
                    Set(manager, "ofPlayer", viewer);
                    Set(state, "myFaction", viewer);
                    Set(colonist, "factionInt", viewer);
                    Set(toggle, "forbiddenInt", !overlay);
                    object[] draw = [toggle, false];
                    Call("ForbiddablePostDrawPatch", "Prefix", draw);
                    var shown = (bool)Field(toggle, "forbiddenInt").GetValue(toggle);
                    Call("ForbiddablePostDrawPatch", "Finalizer", draw);
                    if ((bool)check.Invoke(null, [target, colonist]) != forbidden || (bool)getter.Invoke(toggle, []) != forbidden ||
                        shown != overlay || (bool)Field(toggle, "forbiddenInt").GetValue(toggle) == overlay ||
                        type.EndsWith("Door") && viewer == actor && (bool)Call("AlliedDoors", "Allowed", target, actor) == forbidden)
                        throw new Exception($"Worker, toggle, overlay or door mismatch for {type}: forbidden={forbidden}, X={overlay}");
                }
                Relation("Neutral");
                Set(manager, "ofPlayer", owner);
                Call("Factions.AlliedItems", "Set", map, target, true);
                Verify(actor, true, false);
                Relation("Ally");
                Verify(actor, false, false);
                foreach (var sender in new[] { actor, owner })
                foreach (var value in new[] { true, false })
                {
                    Set(manager, "ofPlayer", sender);
                    Set(state, "myFaction", sender == actor ? owner : actor);
                    if (!(bool)Call("SetForbidPatch", "Prefix", toggle, target, value))
                        throw new Exception($"Forbidden setter skipped for {type}");
                    Verify(actor, value, value);
                    Verify(owner, value, value);
                    if (value)
                    {
                        Relation("Neutral");
                        Verify(actor, true, false);
                        Verify(owner, true, true);
                        Relation("Ally");
                        Verify(actor, true, true);
                    }
                }
                foreach (var kind in new[] { "Neutral", "Hostile" })
                {
                    Relation(kind);
                    Verify(actor, true, false);
                    Verify(owner, false, false);
                }
                Relation("Ally");
                Verify(actor, false, false);
            }
            Console.WriteLine("ALLIES owner-only save flags, both toggles, worker checks, X overlays, doors and separation");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Set(manager, "ofPlayer", actor);
            Set(state, "myFaction", oldViewer);
            Relation("Ally");
        }
    }

    internal static void Orders(Assembly game, Assembly mp, object map, object comp, object actor, object owner)
    {
        Type G(string name) => game.GetType("Verse." + name, true);
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(Type type) => RuntimeHelpers.GetUninitializedObject(type);
        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        var binding = AccessTools.Field(game.GetType("RimWorld.DefOfHelper"), "bindingNow");
        var before = binding.GetValue(null);
        var defs = (System.Collections.IList)AccessTools.PropertyGetter(
            G("DefDatabase`1").MakeGenericType(G("DesignationDef")), "AllDefsListForReading").Invoke(null, []);
        var harmony = new Harmony("versus.checks.buildingOrders");
        var manager = G("DesignationManager");
        var resident = Client("FactionMapData");
        var cell = Activator.CreateInstance(G("IntVec3"), [0, 0, 0]);
        var building = New(G("Building"));
        Set(building, "def", New(G("ThingDef")));
        Set(building, "factionInt", owner);
        Set(map, "cellIndices", Activator.CreateInstance(G("CellIndices"), [1, 1]));
        var info = New(G("MapInfo"));
        Set(info, "sizeInt", Activator.CreateInstance(G("IntVec3"), [1, 1, 1]));
        Set(map, "info", info);
        var grid = Activator.CreateInstance(G("ThingGrid"), [map]);
        Set(map, "thingGrid", grid);
        Set(map, "listerThings", Activator.CreateInstance(G("ListerThings"), [Enum.ToObject(G("ListerThingsUse"), 0), null]));
        ((System.Collections.IList)AccessTools.Method(G("ThingGrid"), "ThingsListAt").Invoke(grid, [cell])).Add(building);
        var cancel = New(game.GetType("RimWorld.Designator_Cancel"));
        var flick = New(game.GetType("RimWorld.CompFlickable"));
        Set(flick, "switchOnInt", true);
        Set(flick, "parent", building);
        var comps = (System.Collections.IList)Activator.CreateInstance(AccessTools.Field(G("Building"), "comps").FieldType);
        comps.Add(flick);
        Set(building, "comps", comps);
        try
        {
            binding.SetValue(null, true);
            foreach (var name in new[] { "OnBuilding", "OnFloor", "Complete" })
                harmony.CreateClassProcessor(Client("Factions.BuildingWork+" + name)).Patch();
            foreach (var name in new[] { "CanCancel", "Cancel", "Floors" })
                harmony.CreateClassProcessor(Client("Factions.SharedCancellation+" + name)).Patch();
            foreach (var name in new[] { "Deconstruct", "Uninstall", "Flick", "EjectFuel", "Open", "PaintBuilding",
                         "RemovePaintBuilding", "RemoveFloor", "RemoveFoundation", "PaintFloor", "RemovePaintFloor",
                         "Mine", "Hunt", "CutPlant", "Haul" })
            {
                bool floor = name.EndsWith("Floor") || name is "RemoveFoundation" or "Mine";
                var field = AccessTools.Field(game.GetType("RimWorld.DesignationDefOf"), name);
                var previous = field.GetValue(null);
                var def = New(G("DesignationDef"));
                Set(def, "targetType", Enum.Parse(G("TargetType"), floor ? "Cell" : "Thing"));
                Set(def, "designateCancelable", name != "Flick");
                Set(def, "index", (ushort)defs.Count);
                defs.Add(def);
                field.SetValue(null, def);
                try
                {
                    var local = Activator.CreateInstance(manager, [map]);
                    var remote = Activator.CreateInstance(manager, [map]);
                    Set(map, "designationManager", local);
                    var data = New(resident);
                    var ally = New(resident);
                    var allies = Array.CreateInstance(resident, 1);
                    allies.SetValue(ally, 0);
                    Set(data, "designationManager", local);
                    Set(data, "colony", actor);
                    Set(data, "allies", allies);
                    Set(ally, "designationManager", remote);
                    Set(ally, "colony", owner);
                    Set(comp, "selected", data);
                    var target = floor ? cell : building;
                    var order = New(G("Designation"));
                    Set(order, "designationManager", remote);
                    Set(order, "target", Activator.CreateInstance(G("LocalTargetInfo"), [target]));
                    Set(order, "def", def);
                    AccessTools.Method(manager, "IndexDesignation").Invoke(remote, [order]);
                    var lookup = AccessTools.Method(manager, floor ? "DesignationAt" : "DesignationOn",
                        [G(floor ? "IntVec3" : "Thing"), G("DesignationDef")]);
                    object Find(object source) => lookup.Invoke(source, [target, def]);
                    if (name is "Mine" or "Hunt" or "CutPlant" or "Haul")
                    {
                        AccessTools.Method(cancel.GetType(), "DesignateSingleCell").Invoke(cancel, [cell]);
                        if (Find(local) != null || Find(remote) != order)
                            throw new Exception($"Cancel exposed or removed another colony's {name} order");
                        continue;
                    }
                    if (Find(local) != order || Find(remote) != order)
                        throw new Exception($"Missing shared order: {name}");
                    Set(data, "allies", Array.CreateInstance(resident, 0));
                    if (Find(local) != null) throw new Exception($"Order still shared after separation: {name}");
                    Set(data, "allies", allies);
                    AccessTools.Method(order.GetType(), "Delete").Invoke(order, []);
                    if (Find(local) != null || Find(remote) != null)
                        throw new Exception($"Completed order still in ally's manager: {name}");
                    void Add(object source)
                    {
                        Set(order, "designationManager", source);
                        AccessTools.Method(manager, "IndexDesignation").Invoke(source, [order]);
                        Set(flick, "wantSwitchOn", false);
                    }
                    void Removed(string operation)
                    {
                        if (Find(local) != null || Find(remote) != null)
                            throw new Exception($"{operation} left {name} in the owning manager");
                        if (name == "Flick" && !(bool)AccessTools.Field(flick.GetType(), "wantSwitchOn").GetValue(flick))
                            throw new Exception($"{operation} left a pending switch");
                    }
                    foreach (var targetOwner in new[] { actor, owner })
                    {
                        Set(building, "factionInt", targetOwner);
                        foreach (var drag in floor ? new[] { true } : new[] { false, true })
                        {
                            Add(remote);
                            var accepted = AccessTools.Method(cancel.GetType(), drag ? "CanDesignateCell" : "CanDesignateThing")
                                .Invoke(cancel, [drag ? cell : building]);
                            if (!(bool)AccessTools.PropertyGetter(accepted.GetType(), "Accepted").Invoke(accepted, []))
                                throw new Exception($"Cancel unavailable: {name}, drag={drag}");
                            AccessTools.Method(cancel.GetType(), drag ? "DesignateSingleCell" : "DesignateThing")
                                .Invoke(cancel, [drag ? cell : building]);
                            Removed(drag ? "Drag" : "Reverse designator");
                        }
                    }
                    if (name == "RemoveFoundation")
                    {
                        var terrain = New(G("TerrainDef"));
                        var gridLayers = New(G("TerrainGrid"));
                        foreach (var layer in new[] { "topGrid", "underGrid", "foundationGrid" })
                        {
                            var array = Array.CreateInstance(G("TerrainDef"), 1);
                            array.SetValue(terrain, 0);
                            Set(gridLayers, layer, array);
                        }
                        Set(map, "terrainGrid", gridLayers);
                        var ledger = Activator.CreateInstance(Client("Factions.TerrainOwnership"));
                        Set(comp, "terrainOwnership", ledger);
                        void Own(string layer, int id) => AccessTools.Method(ledger.GetType(), "Set").Invoke(ledger,
                            [0, Enum.Parse(Client("Factions.TerrainLayer"), layer), terrain, id]);
                        foreach (var (top, foundation) in new[] { (2, 1), (1, 2), (1, 1) })
                        {
                            Own("Top", top);
                            Own("Foundation", foundation);
                            Add(local);
                            bool lost = top == 2 || foundation == 2;
                            var work = Client("Factions.BuildingWork");
                            if ((bool)AccessTools.Method(work, "FormerFloor").Invoke(null, [map, cell, def, owner]) != lost)
                                throw new Exception("Priority work ignored a foundation removal layer");
                            AccessTools.Method(work, "Separate").Invoke(null, [map, actor, owner]);
                            if ((Find(local) == null) != lost)
                                throw new Exception("Separation mishandled layered foundation removal");
                        }
                        Set(comp, "terrainOwnership", null);
                        Set(map, "terrainGrid", null);
                    }
                    if (name is "Open" or "Flick")
                    {
                        Add(local);
                        AccessTools.Method(Client("Factions.BuildingWork"), "Separate").Invoke(null, [map, actor, owner]);
                        Removed("Separation");
                    }
                }
                finally
                {
                    field.SetValue(null, previous);
                    defs.Remove(def);
                }
            }
            FloorJobs(game, mp, map, comp, actor, owner);
            Console.WriteLine("ALLIES lookup, drag and reverse cancellation, flick state, separation and completion in both managers");
        }
        finally
        {
            Set(comp, "selected", null);
            Set(map, "designationManager", null);
            harmony.UnpatchAll(harmony.Id);
            binding.SetValue(null, before);
        }
    }

    static void FloorJobs(Assembly game, Assembly mp, object map, object comp, object actor, object owner)
    {
        Type G(string name) => game.GetType("Verse." + name, true);
        Type Client(string name) => mp.GetType("Multiplayer.Client.Factions." + name, true);
        object New(Type type) => RuntimeHelpers.GetUninitializedObject(type);
        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        object Cell(int x) => Activator.CreateInstance(G("IntVec3"), [x, 0, 0]);
        object Target(int x) => Activator.CreateInstance(G("LocalTargetInfo"), [Cell(x)]);
        var grid = New(G("TerrainGrid"));
        var terrain = New(G("TerrainDef"));
        var top = Array.CreateInstance(G("TerrainDef"), 2);
        top.SetValue(terrain, 0);
        top.SetValue(terrain, 1);
        Set(grid, "topGrid", top);
        Set(grid, "underGrid", Array.CreateInstance(G("TerrainDef"), 2));
        Set(grid, "foundationGrid", Array.CreateInstance(G("TerrainDef"), 2));
        Set(map, "terrainGrid", grid);
        Set(map, "cellIndices", Activator.CreateInstance(G("CellIndices"), [2, 1]));
        Set(AccessTools.Field(G("Map"), "info").GetValue(map), "sizeInt", Activator.CreateInstance(G("IntVec3"), [2, 1, 1]));
        Set(map, "thingGrid", Activator.CreateInstance(G("ThingGrid"), [map]));
        var ledger = Activator.CreateInstance(Client("TerrainOwnership"));
        Set(comp, "terrainOwnership", ledger);
        for (int i = 0; i < 2; i++)
            AccessTools.Method(ledger.GetType(), "Set").Invoke(ledger, [i, Enum.Parse(Client("TerrainLayer"), "Top"), terrain, i + 1]);
        var pawn = New(G("Pawn"));
        Set(pawn, "factionInt", actor);
        void Relation(string kind) => AccessTools.Method(Client("RelationOffers"), "Set").Invoke(null,
            [actor, owner, Enum.Parse(game.GetType("RimWorld.FactionRelationKind"), kind)]);
        try
        {
            foreach (var name in new[] { "RemoveFloor", "PaintFloor", "RemovePaintFloor" })
            {
                var field = AccessTools.Field(game.GetType("RimWorld.JobDefOf"), name);
                var previous = field.GetValue(null);
                var jobDef = New(G("JobDef"));
                var job = New(G("AI.Job"));
                var giver = New(game.GetType("RimWorld.WorkGiver_" + (name == "RemoveFloor" ? "ConstructRemoveFloor" : name)));
                var tool = New(game.GetType("RimWorld.Designator_" + (name == "RemovePaintFloor" ? "RemovePaint" : name)));
                try
                {
                    field.SetValue(null, jobDef);
                    Set(job, "def", jobDef);
                    foreach (var kind in new[] { "Neutral", "Hostile", "Ally" })
                    {
                        Relation(kind);
                        bool shared = kind == "Ally";
                        var can = AccessTools.Method(Client("ProtectFloors"), "Prefix");
                        var issue = AccessTools.Method(Client("ProtectFloorOrders"), "Prefix");
                        var work = AccessTools.Method(Client("BuildingWork+FloorJobs"), "Prefix");
                        if ((bool)can.Invoke(null, [tool, Cell(1), null]) != shared ||
                            (bool)issue.Invoke(null, [tool, Cell(1)]) != shared ||
                            (bool)work.Invoke(null, [giver, pawn, Cell(1)]) != shared ||
                            !(bool)work.Invoke(null, [giver, pawn, Cell(0)]))
                            throw new Exception($"Wrong {kind} tool, command or worker permission for {name}");
                        if (name == "RemoveFloor") continue;
                        var queue = (System.Collections.IList)Activator.CreateInstance(AccessTools.Field(job.GetType(), "targetQueueA").FieldType);
                        queue.Add(Target(1));
                        queue.Add(Target(0));
                        Set(job, "targetA", AccessTools.PropertyGetter(G("LocalTargetInfo"), "Invalid").Invoke(null, []));
                        Set(job, "targetQueueA", queue);
                        var counts = new List<int>();
                        Set(job, "countQueue", counts);
                        Set(job, "count", 2);
                        if ((bool)AccessTools.Method(Client("AlliedJobs"), "Allowed").Invoke(null, [map, actor, job]) != shared ||
                            queue.Count != 2 || !queue.Contains(Target(1)) || counts.Count != 0 ||
                            (int)AccessTools.Field(job.GetType(), "count").GetValue(job) != 2)
                            throw new Exception($"Lost target or dye during {name} interruption: {kind}");
                        counts.Add(2);
                        object[] args = [pawn, Cell(0), job];
                        AccessTools.Method(Client("BuildingWork+PaintJobs"), "Postfix").Invoke(null, args);
                        if (args[2] == null || queue.Count != (shared ? 2 : 1) || !queue.Contains(Target(0)) ||
                            name == "PaintFloor" && counts[0] != queue.Count)
                            throw new Exception($"Wrong {kind} neighbors for {name}");
                    }
                }
                finally { field.SetValue(null, previous); }
            }
        }
        finally
        {
            Relation("Ally");
            Set(map, "terrainGrid", null);
            Set(comp, "terrainOwnership", null);
        }
    }

    internal static void Check(Assembly game, Assembly mp, object actor, object other)
    {
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        object Call(string type, string name, params object[] args) =>
            AccessTools.Method(Client(type), name).Invoke(null, args);
        void Relation(string kind) => Call("Factions.RelationOffers", "Set", actor, other,
            Enum.Parse(game.GetType("RimWorld.FactionRelationKind"), kind));
        object Thing(string type, object faction, string category = "Building")
        {
            var thing = New(type);
            var def = New("Verse.ThingDef");
            Set(def, "category", Enum.Parse(game.GetType("Verse.ThingCategory"), category));
            Set(thing, "def", def);
            Set(thing, "factionInt", faction);
            Set(thing, "mapIndexOrState", (sbyte)0);
            return thing;
        }
        var table = Thing("RimWorld.Building_WorkTable", other);
        var stack = New("RimWorld.BillStack");
        Set(stack, "billGiver", table);
        Set(table, "billStack", stack);
        var bill = New("RimWorld.Bill_Production");
        Set(bill, "billStack", stack);
        var flick = New("RimWorld.CompFlickable");
        Set(flick, "parent", table);
        var pawn = Thing("Verse.Pawn", other, "Pawn");
        var plan = Thing("RimWorld.Blueprint_Build", other, "Ethereal");
        var install = Thing("RimWorld.Blueprint_Install", other, "Ethereal");
        var floor = Thing("RimWorld.Frame", other, "Ethereal");
        var frame = Thing("RimWorld.Frame", other);
        var ours = Thing("RimWorld.Blueprint_Build", actor, "Ethereal");
        object Def(object thing) => AccessTools.Field(thing.GetType(), "def").GetValue(thing);
        foreach (var target in new[] { plan, install, floor, frame, ours })
        {
            Set(Def(target), "entityDefToBuild", target == floor ? New("Verse.TerrainDef") : Def(table));
            Set(Def(target), "isFrameInt", target == floor || target == frame);
        }
        bool Field(object target) => (bool)Call("Factions.CommandOwnership", "Field", target, "value");
        bool Ignore(object target) => (bool)Call("CanPlaceBlueprintAtPatch", "HiddenPlan", target);
        bool SkipWipe(object placing, object target) => (bool)Call("CanPlaceBlueprintAtPatch", "PreservePlan", Def(placing), target);
        bool Method(MethodInfo method, object target, object arg) =>
            (bool)Call("Factions.CommandOwnership", "Method", method, target, new[] { arg }, false);
        var forbid = New("RimWorld.CompForbiddable");
        var setter = AccessTools.PropertySetter(forbid.GetType(), "Forbidden");
        var add = AccessTools.Method(stack.GetType(), "AddBill");
        var spawn = AccessTools.Field(Client("SpawningBlueprint"), "current");
        var previous = spawn.GetValue(null);
        try
        {
            foreach (var kind in new[] { "Ally", "Neutral", "Hostile", "Ally" })
            {
                Relation(kind);
                bool shared = kind == "Ally";
                if (Field(flick) != shared || Field(bill) != shared || Method(add, stack, bill) != shared ||
                    (bool)Call("ModCompat.NiceBills", "Own", table, actor) != shared ||
                    (bool)Call("Factions.OwnedDesignations", "Allowed", table, actor) != shared ||
                    (bool)Call("Factions.ProtectBuildingOrders", "Prefix", table) != shared ||
                    (bool)Call("Factions.ProtectClaimOrders", "Prefix", table))
                    throw new Exception($"Building or bill ownership mismatch: {kind}");
                var selected = new List<object> { ours, plan, install, frame, table, pawn };
                Call("Factions.CommandTarget", "FilterSelection", selected, actor);
                if (selected.Count != (shared ? 5 : 1) || !selected.Contains(ours) || selected.Contains(pawn))
                    throw new Exception($"Unsafe mixed selection: {kind}");
                foreach (var target in new[] { plan, install, frame, floor })
                {
                    Set(forbid, "parent", target);
                    if (Method(setter, forbid, true) != shared || Method(setter, forbid, false) != shared ||
                        (bool)Call("OpponentBlueprints", "IsOpponent", target, actor) == shared ||
                        (Call("Factions.AlliedBuildingControls", "Controller", target) == actor) != shared ||
                        (Call("GetForbidPatch", "ForbidOwner", target, actor) == other) != shared)
                        throw new Exception($"Plan controls mismatch: {kind}, {target.GetType().Name}");
                }
                var things = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(game.GetType("Verse.Thing")));
                foreach (var item in new[] { plan, install, floor, frame, ours }) things.Add(item);
                var visible = (System.Collections.IList)Call("PlacementThings", "Visible", things);
                if (things.Count != 5 || visible.Count != (shared ? 5 : 2) ||
                    visible[visible.Count - 2] != frame || visible[visible.Count - 1] != ours ||
                    shared && visible != things)
                    throw new Exception($"Grid filtering changed native placement order: {kind}");
                if (Ignore(ours) || Ignore(frame) || Ignore(plan) == shared || Ignore(install) == shared ||
                    Ignore(floor) == shared || SkipWipe(ours, plan) == shared || SkipWipe(frame, plan) ||
                    SkipWipe(floor, plan) || SkipWipe(table, plan))
                    throw new Exception($"Placement or solid replacement mismatch: {kind}");
                foreach (var loading in new[] { true, false })
                {
                    spawn.SetValue(null, Activator.CreateInstance(spawn.FieldType, [plan, loading]));
                    if (SkipWipe(plan, ours) != (loading || !shared) || SkipWipe(plan, install))
                        throw new Exception($"Spawn used the viewer's faction: {kind}, loading={loading}");
                    spawn.SetValue(null, previous);
                }
                foreach (var type in new[] { "Building_GravEngine", "Building_Throne", "Building_MechGestator",
                             "Building_PassengerShuttle", "Building_GrowthVat", "Building_ShipComputerCore" })
                    if (Field(Thing("RimWorld." + type, other))) throw new Exception($"Shared private control: {type}");
                if ((bool)Call("Factions.CommandTarget", "Allowed", table, actor))
                    throw new Exception("General ritual and transport permissions changed");
            }
            Console.WriteLine("ALLIES buildings, bills, selection, plans, frames, install, load and separation");
        }
        finally
        {
            spawn.SetValue(null, previous);
            Relation("Ally");
        }
    }
}
