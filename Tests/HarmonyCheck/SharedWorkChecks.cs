using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class SharedWorkChecks
{
    static object stacks;
    static object occupant;
    static bool ticking;
    static object Patient(int slot) => slot == 1 ? occupant : null;

    static IEnumerable<CodeInstruction> Fixture(IEnumerable<CodeInstruction> _, MethodBase __originalMethod)
    {
        if (__originalMethod.Name == "get_Ticking")
            yield return CodeInstruction.LoadField(typeof(SharedWorkChecks), nameof(ticking));
        else if (__originalMethod.Name is "IsForbidden" or "get_InInterface")
            yield return new CodeInstruction(OpCodes.Ldc_I4_0);
        else if (__originalMethod.Name != "EndCurrentJob")
        {
            if (__originalMethod.Name == "GetCurOccupant")
            {
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return CodeInstruction.Call(typeof(SharedWorkChecks), nameof(Patient));
            }
            else yield return CodeInstruction.LoadField(typeof(SharedWorkChecks), nameof(stacks));
            yield return new CodeInstruction(OpCodes.Castclass, ((MethodInfo)__originalMethod).ReturnType);
        }
        yield return new CodeInstruction(OpCodes.Ret);
    }

    static void Materials(Assembly game, Assembly mp, object pawn, object second)
    {
        Type G(string name) => game.GetType("Verse." + name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(Type type) => RuntimeHelpers.GetUninitializedObject(type);
        var map = New(G("Map"));
        var lister = New(G("ListerThings"));
        AccessTools.Field(map.GetType(), "listerThings").SetValue(map, lister);
        var comp = New(M("MultiplayerMapComp"));
        var cache = Activator.CreateInstance(M("Factions.ConstructionMaterials"));
        AccessTools.Field(comp.GetType(), "map").SetValue(comp, map);
        AccessTools.Field(comp.GetType(), "constructionMaterials").SetValue(comp, cache);
        var state = AccessTools.Field(M("Multiplayer"), "game").GetValue(null);
        var maps = AccessTools.Field(state.GetType(), "mapComps");
        var previous = maps.GetValue(state);
        var list = (IList)Activator.CreateInstance(maps.FieldType);
        list.Add(comp);
        var need = New(G("ThingDef"));
        var stack = New(G("Thing"));
        var amount = AccessTools.Field(stack.GetType(), "stackCount");
        var lookup = AccessTools.Method(lister.GetType(), "ThingsOfDef");
        var stock = (IList)Activator.CreateInstance(lookup.ReturnType);
        stock.Add(stack);
        var harmony = new Harmony("tests.allies.materials");
        try
        {
            stacks = stock;
            maps.SetValue(state, list);
            foreach (var target in new[] { lookup, AccessTools.PropertyGetter(M("Multiplayer"), "Ticking"),
                         AccessTools.Method(game.GetType("RimWorld.ForbidUtility"), "IsForbidden", [G("Thing"), G("Pawn")]) })
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(SharedWorkChecks), nameof(Fixture)));
            var check = AccessTools.Method(M("Factions.ConstructionMaterials+Check"), "Prefix");
            var clear = AccessTools.Method(M("Factions.ConstructionMaterials+Clear"), "Postfix");
            bool Has(object worker, int requested)
            {
                object[] args = [map, need, requested, worker, false];
                if ((bool)check.Invoke(null, args)) throw new Exception("Used vanilla availability cache");
                return (bool)args[4];
            }
            amount.SetValue(stack, 1);
            ticking = false;
            if (Has(pawn, 10)) throw new Exception("Menu found missing stock");
            amount.SetValue(stack, 12);
            ticking = true;
            if (Has(pawn, 20) || !Has(pawn, 10)) throw new Exception("Expensive plan suppressed affordable plan");
            ticking = false;
            amount.SetValue(stack, 0);
            if (Has(pawn, 10)) throw new Exception("Menu read the tick cache");
            ticking = true;
            if (!Has(pawn, 10) || Has(second, 10)) throw new Exception("Shared stock result across contexts or pawns");
            clear.Invoke(null, [map]);
            amount.SetValue(stack, 4);
            var extra = New(G("Thing"));
            amount.SetValue(extra, 5);
            stock.Add(extra);
            if (!Has(pawn, 2) || !Has(pawn, 9) || Has(pawn, 10)) throw new Exception("Partial count treated as total");
            var available = AccessTools.Method(cache.GetType(), "Available");
            var hot = Expression.Lambda<Func<bool>>(Expression.Call(available, Expression.Constant(map),
                Expression.Constant(need), Expression.Constant(9), Expression.Constant(pawn), Expression.Constant(cache))).Compile();
            for (int i = 0; i < 2048; ++i) hot();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4096; ++i)
                if (!hot()) throw new Exception("Lost a cached material count");
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            if (bytes != 0) throw new Exception($"Construction material hits allocated {bytes} bytes");
            Console.WriteLine("ALLIES construction material cache hits: 0 bytes in 4096 calls");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            maps.SetValue(state, previous);
            stacks = null;
            ticking = false;
        }
    }

    internal static void Check(Assembly game, Assembly mp, object own, object ally, object neutral, object enemy)
    {
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        FieldInfo Field(object obj, string name) => AccessTools.Field(obj.GetType(), name);
        void Set(object obj, string name, object value) => Field(obj, name).SetValue(obj, value);
        IList List(object obj, string name)
        {
            var list = (IList)Activator.CreateInstance(Field(obj, name).FieldType);
            Set(obj, name, list);
            return list;
        }
        MethodInfo Rule(string type, string name) =>
            AccessTools.Method(mp.GetType("Multiplayer.Client.Factions." + type, true), name);
        int nextId = 1;
        object Colonist(object faction)
        {
            var pawn = New("Verse.Pawn");
            var def = New("Verse.ThingDef");
            var race = New("Verse.RaceProperties");
            Set(race, "intelligence", Enum.Parse(game.GetType("Verse.Intelligence"), "Humanlike"));
            Set(def, "race", race);
            Set(pawn, "def", def);
            Set(pawn, "factionInt", faction);
            Set(pawn, "thingIDNumber", nextId++);
            return pawn;
        }

        var worker = Colonist(own);
        Materials(game, mp, worker, Colonist(own));
        var plan = New("RimWorld.Blueprint_Build");
        Set(plan, "mapIndexOrState", (sbyte)-1);
        var frame = New("RimWorld.Frame");
        var building = New("Verse.Building");
        var work = Rule("AlliedConstruction+WorkFaction", "Owner");
        foreach (var target in new[] { plan, frame, building })
        foreach (var owner in new[] { own, ally, neutral, enemy })
        {
            Set(target, "factionInt", owner);
            bool allowed = owner == own || owner == ally;
            if ((work.Invoke(null, [target, worker]) == own) != allowed)
                throw new Exception($"Construction access mismatch: {target.GetType().Name}");
        }
        var def = New("Verse.ThingDef");
        Set(def, "category", Enum.Parse(game.GetType("Verse.ThingCategory"), "Building"));
        Set(frame, "def", def);
        Set(plan, "factionInt", ally);
        var complete = Rule("AlliedConstruction+Build", "SetOwner");
        complete.Invoke(null, [frame, own, plan]);
        if (Field(frame, "factionInt").GetValue(frame) != ally) throw new Exception("Worker took the frame");
        Set(building, "def", def);
        Set(building, "factionInt", ally);
        var move = New("RimWorld.Blueprint_Install");
        Set(move, "factionInt", own);
        Set(move, "buildingToReinstall", building);
        complete.Invoke(null, [building, own, move]);
        if (Field(building, "factionInt").GetValue(building) != ally) throw new Exception("Move changed building owner");
        Console.WriteLine("ALLIES construction access, blueprint completion and reinstall ownership");

        var wrapper = New("RimWorld.MinifiedThing");
        Set(move, "mapIndexOrState", (sbyte)-1);
        Set(move, "buildingToReinstall", null);
        Set(move, "miniToInstall", wrapper);
        var record = Rule("ItemOwnership", "Record");
        var eligible = Rule("AlliedConstruction", "Eligible");
        bool Install() => (bool)eligible.Invoke(null, [move, worker]);
        Set(building, "factionInt", neutral);
        var contents = Activator.CreateInstance(game.GetType("Verse.ThingOwner`1").MakeGenericType(game.GetType("Verse.Thing")), [wrapper]);
        ((IList)Field(contents, "innerList").GetValue(contents)).Add(building);
        Set(wrapper, "innerContainer", contents);
        foreach (var owner in new[] { own, ally, neutral, enemy, null })
        {
            record.Invoke(null, [wrapper, owner]);
            if (Install() != (owner != neutral && owner != enemy)) throw new Exception("Install ignored current item owner");
        }
        var jobs = New("Verse.AI.Pawn_JobTracker");
        Set(worker, "jobs", jobs);
        var installJob = New("Verse.AI.Job");
        Set(jobs, "curJob", installJob);
        Set(installJob, "targetA", Activator.CreateInstance(game.GetType("Verse.LocalTargetInfo"), [wrapper]));
        Set(installJob, "targetB", Activator.CreateInstance(game.GetType("Verse.LocalTargetInfo"), [move]));
        var installPatch = new Harmony("tests.allies.install");
        try
        {
            installPatch.Patch(AccessTools.Method(jobs.GetType(), "EndCurrentJob"),
                transpiler: new HarmonyMethod(typeof(SharedWorkChecks), nameof(Fixture)));
            var replace = Rule("AlliedConstruction+Build", "Prefix");
            object[] args = [move, worker, false];
            record.Invoke(null, [wrapper, own]);
            if (!(bool)replace.Invoke(null, args)) throw new Exception("Own purchase blocked by stale inner faction");
            record.Invoke(null, [wrapper, enemy]);
            if ((bool)replace.Invoke(null, args) || !(bool)args[2])
                throw new Exception("Install job continued after ownership changed");
            installPatch.Patch(AccessTools.PropertyGetter(mp.GetType("Multiplayer.Client.Multiplayer"), "InInterface"),
                transpiler: new HarmonyMethod(typeof(SharedWorkChecks), nameof(Fixture)));
            var carry = Activator.CreateInstance(game.GetType("Verse.Pawn_CarryTracker"), [worker]);
            var hands = Field(carry, "innerContainer").GetValue(carry);
            Set(worker, "carryTracker", carry);
            Set(wrapper, "holdingOwner", hands);
            ((IList)Field(hands, "innerList").GetValue(hands)).Add(wrapper);
            var item = New("Verse.ThingDef");
            Set(item, "category", Enum.Parse(game.GetType("Verse.ThingCategory"), "Item"));
            Set(wrapper, "def", item);
            var pickup = Rule("ItemOwnership+Pickup", "Postfix");
            var drop = Rule("ItemOwnership+Drop", "Prefix");
            var get = Rule("ItemOwnership", "Get");
            var relation = ((IList)Field(own, "relations").GetValue(own))[0];
            var kind = Field(relation, "kind");
            var allied = kind.GetValue(relation);
            try
            {
                foreach (var cause in new[] { "drafted", "alliance ended", "downed" })
                {
                    record.Invoke(null, [wrapper, ally]);
                    Set(jobs, "curJob", installJob);
                    pickup.Invoke(null, [hands, wrapper]);
                    if (get.Invoke(null, [wrapper]) != ally) throw new Exception("Install pickup took ownership");
                    if (cause == "downed")
                    {
                        var health = New("Verse.Pawn_HealthTracker");
                        Set(health, "healthState", Enum.Parse(Field(health, "healthState").FieldType, "Down"));
                        Set(worker, "health", health);
                    }
                    else Set(jobs, "curJob", null);
                    if (cause == "alliance ended")
                    {
                        kind.SetValue(relation, Enum.Parse(kind.FieldType, "Neutral"));
                        Set(move, "miniToInstall", null);
                    }
                    drop.Invoke(null, [wrapper]);
                    if (get.Invoke(null, [wrapper]) != ally) throw new Exception($"Install drop took ownership: {cause}");
                    kind.SetValue(relation, allied);
                    Set(move, "miniToInstall", wrapper);
                }
                Set(jobs, "curJob", null);
                pickup.Invoke(null, [hands, wrapper]);
                drop.Invoke(null, [wrapper]);
                if (get.Invoke(null, [wrapper]) != own) throw new Exception("Ordinary minified haul lost its new owner");
                Console.WriteLine("ALLIES construction installation drops: drafted, alliance ended, downed and normal haul");
            }
            finally
            {
                kind.SetValue(relation, allied);
                Set(worker, "health", null);
                Set(worker, "carryTracker", null);
                Set(wrapper, "holdingOwner", null);
            }
        }
        finally
        {
            installPatch.UnpatchAll(installPatch.Id);
            Set(worker, "jobs", null);
        }
        record.Invoke(null, [wrapper, own]);
        Set(building, "factionInt", ally);
        complete.Invoke(null, [building, own, move]);
        if (Field(building, "factionInt").GetValue(building) != own) throw new Exception("Sold building returned to old ally");
        Set(move, "miniToInstall", null);
        Set(move, "buildingToReinstall", building);
        Set(building, "factionInt", neutral);
        if (Install()) throw new Exception("Moved a standing neutral building");
        Set(building, "factionInt", ally);
        if (!Install()) throw new Exception("Could not reinstall an allied building");
        Console.WriteLine("ALLIES construction install uses current wrapper owner and preserves standing owner");

        var other = New("RimWorld.Blueprint_Build");
        var blueprintDef = New("Verse.ThingDef");
        Set(blueprintDef, "entityDefToBuild", def);
        Set(plan, "def", blueprintDef);
        Set(plan, "thingIDNumber", 20);
        Set(other, "thingIDNumber", 21);
        Set(other, "def", blueprintDef);
        Set(other, "factionInt", own);
        Set(frame, "def", blueprintDef);
        Set(frame, "thingIDNumber", 22);
        var overrides = Rule("AlliedConstruction", "Overrides");
        bool Wins(object first, object second) => (bool)overrides.Invoke(null, [first, second]);
        foreach (var buildable in new[] { def, New("Verse.TerrainDef") })
        {
            Set(blueprintDef, "entityDefToBuild", buildable);
            if (!Wins(plan, other) || Wins(other, plan) || !Wins(frame, other))
                throw new Exception("Overlapping allied plans did not select the same winner");
        }
        foreach (var outsider in new[] { neutral, enemy })
        {
            Set(plan, "factionInt", outsider);
            if (Wins(plan, other)) throw new Exception("A foreign plan took priority");
        }
        Set(plan, "factionInt", ally);
        var nearby = Rule("AlliedConstruction+Delivery", "Prefix");
        if ((bool)nearby.Invoke(null, [plan, other, worker]))
            throw new Exception("An allied delivery displaced a local destination");
        Console.WriteLine("ALLIES construction overlap for buildings and floors, delivery order");

        void Separation(object bed)
        {
            var binding = AccessTools.Field(game.GetType("RimWorld.DefOfHelper"), "bindingNow");
            var before = binding.GetValue(null);
            var relation = ((IList)Field(own, "relations").GetValue(own))[0];
            var kind = Field(relation, "kind");
            var original = kind.GetValue(relation);
            var allowed = Rule("AlliedJobs", "Allowed");
            var construction = Rule("BuildingWork", "Allowed");
            var job = New("Verse.AI.Job");
            object Target(object t) => Activator.CreateInstance(game.GetType("Verse.LocalTargetInfo"), [t]);
            var queue = List(job, "targetQueueA");
            var localBuilding = New("Verse.Building");
            Set(localBuilding, "factionInt", own);
            Set(localBuilding, "def", def);
            try
            {
                binding.SetValue(null, true);
                foreach (var name in new[] { "FinishFrame", "Repair", "FixBrokenDownBuilding", "RearmTurret",
                             "Uninstall", "Deconstruct", "Open", "PaintBuilding", "RemovePaintBuilding", "LayDown", "HaulToContainer" })
                {
                    var field = AccessTools.Field(game.GetType("RimWorld.JobDefOf"), name);
                    var previous = field.GetValue(null);
                    try
                    {
                        var jobDef = New("Verse.JobDef");
                        field.SetValue(null, jobDef);
                        Set(job, "def", jobDef);
                        queue.Clear();
                        bool paint = name is "PaintBuilding" or "RemovePaintBuilding";
                        Set(job, "targetA", Target(name switch
                        {
                            "FinishFrame" => frame, "LayDown" => bed,
                            "PaintBuilding" or "RemovePaintBuilding" => localBuilding, "HaulToContainer" => other, _ => building
                        }));
                        Set(job, "targetC", Target(name == "HaulToContainer" ? plan : other));
                        foreach (var status in new[] { "Ally", "Neutral", "Hostile" })
                        {
                            kind.SetValue(relation, Enum.Parse(kind.FieldType, status));
                            var accept = name == "HaulToContainer" ? construction : allowed;
                            if (paint)
                            {
                                queue.Clear();
                                queue.Add(Target(building));
                                queue.Add(Target(localBuilding));
                                var counts = new List<int> { 2 };
                                Set(job, "countQueue", counts);
                                if ((bool)accept.Invoke(null, [null, own, job]) != (status == "Ally") ||
                                    queue.Count != 2 || counts[0] != 2)
                                    throw new Exception($"Validation changed a reserved {name} job: {status}");
                                object[] created = [worker, localBuilding, job];
                                Rule("BuildingWork+PaintJobs", "Postfix").Invoke(null, created);
                                if (created[2] == null || !(bool)accept.Invoke(null, [null, own, job]) ||
                                    queue.Count != (status == "Ally" ? 2 : 1) || !queue.Contains(Target(localBuilding)) ||
                                    name == "PaintBuilding" && counts[0] != queue.Count)
                                    throw new Exception($"Wrong queued targets for {name}: {status}");
                                Set(job, "targetA", Target(building));
                            }
                            if ((bool)accept.Invoke(null, [null, own, job]) != (status == "Ally"))
                                throw new Exception($"Stale {name} job after relation changed to {status}");
                            if (paint) Set(job, "targetA", Target(localBuilding));
                            if (name == "Open")
                            {
                                Set(job, "targetA", Target(worker));
                                if (!(bool)accept.Invoke(null, [null, own, job]))
                                    throw new Exception("Open job on non-building restricted");
                                Set(job, "targetA", Target(building));
                            }
                        }
                    }
                    finally { field.SetValue(null, previous); }
                }
            }
            finally
            {
                kind.SetValue(relation, original);
                binding.SetValue(null, before);
            }
            Console.WriteLine("ALLIES construction, maintenance, queued paint and sleep jobs on separation");
        }

        var child = AccessTools.Field(game.GetType("RimWorld.LifeStageDefOf"), "HumanlikeChild");
        var previous = child.GetValue(null);
        try
        {
            child.SetValue(null, RuntimeHelpers.GetUninitializedObject(child.FieldType));
            Set(child.GetValue(null), "bodySizeFactor", 0.5f);
            var bed = New("RimWorld.Building_Bed");
            var props = New("RimWorld.BuildingProperties");
            Set(props, "bed_humanlike", true);
            Set(props, "bed_maxBodySize", 1f);
            Set(def, "building", props);
            Set(bed, "def", def);
            var assignment = New("RimWorld.CompAssignableToPawn_Bed");
            var slots = New("RimWorld.CompProperties_AssignableToPawn");
            Set(slots, "maxAssignedPawnsCount", 1);
            Set(assignment, "props", slots);
            Set(assignment, "parent", bed);
            List(bed, "comps").Add(assignment);
            var owners = List(assignment, "assignedPawns");
            var claim = Rule("AlliedBeds", "CanClaim");
            var rest = Rule("AlliedBeds+BedFaction", "Owner");
            bool CanClaim(object pawn) => (bool)claim.Invoke(null, [bed, pawn]);
            foreach (var owner in new[] { own, ally, neutral, enemy })
            {
                Set(bed, "factionInt", owner);
                bool allowed = owner == own || owner == ally;
                if (CanClaim(worker) != allowed || (rest.Invoke(null, [bed, worker, worker]) == own) != allowed)
                    throw new Exception("Bed access mismatch");
            }
            Set(bed, "factionInt", ally);
            Separation(bed);
            var change = Rule("AlliedBeds", "CanChange");
            var command = Rule("CommandOwnership", "Method");
            var medical = AccessTools.PropertySetter(bed.GetType(), "Medical");
            var sender = AccessTools.Field(mp.GetType("Multiplayer.Client.TickPatch"), "currentExecutingCmdFaction");
            bool Medical(object actor)
            {
                var old = sender.GetValue(null);
                try
                {
                    sender.SetValue(null, actor);
                    bool allowed = (bool)change.Invoke(null, [bed, actor]);
                    if ((bool)command.Invoke(null, [medical, bed, new object[] { false }, false]) != allowed)
                        throw new Exception("Medical toggle and synchronized command disagree");
                    return allowed;
                }
                finally { sender.SetValue(null, old); }
            }
            if (!Medical(own) || !Medical(ally)) throw new Exception("Free allied bed cannot be made medical");
            owners.Add(worker);
            if (Medical(ally)) throw new Exception("Bed owner could evict an allied sleeper with the medical toggle");
            if (!CanClaim(worker) || CanClaim(Colonist(ally))) throw new Exception("Bed owner evicted an allied sleeper");
            owners.Clear();
            owners.Add(Colonist(ally));
            if (CanClaim(worker) || Medical(own)) throw new Exception("Ally could evict a local sleeper");
            owners.Clear();
            var occupantPatch = new Harmony("tests.allies.occupant");
            var type = Field(bed, "forOwnerType").FieldType;
            var prison = Enum.Parse(type, "Prisoner");
            var slave = Enum.Parse(type, "Slave");
            var checkRoom = Rule("AlliedBeds", "CanChangeRoom");
            var room = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(bed.GetType()));
            var first = New("RimWorld.Building_Bed");
            Set(first, "def", def);
            Set(first, "factionInt", ally);
            var firstAssignment = New("RimWorld.CompAssignableToPawn_Bed");
            List(firstAssignment, "assignedPawns");
            List(first, "comps").Add(firstAssignment);
            room.Add(first);
            room.Add(bed);
            bool Room(object next, object pending = null) => (bool)checkRoom.Invoke(null, [room, next, ally, pending]);
            try
            {
                occupantPatch.Patch(AccessTools.Method(bed.GetType(), "GetCurOccupant"),
                    transpiler: new HarmonyMethod(typeof(SharedWorkChecks), nameof(Fixture)));
                Set(def, "size", Activator.CreateInstance(game.GetType("Verse.IntVec2"), [2, 1]));
                Set(bed, "medicalInt", true);
                occupant = worker;
                if (Medical(ally) || !Medical(own)) throw new Exception("Bed owner could evict an unassigned allied patient");
                occupant = Colonist(ally);
                if (Medical(own) || !Medical(ally)) throw new Exception("Ally could evict an unassigned local patient");
                occupant = null;
                if (!Medical(ally) || !Room(prison, room)) throw new Exception("Empty beds cannot change type");
                Set(bed, "medicalInt", false);
                Set(bed, "factionInt", own);
                if (Room(prison) || Room(prison, room) || !Room(slave))
                    throw new Exception("Room change did not distinguish prisoner conversion from a single-bed change");
                var callback = (MethodInfo)Rule("AlliedBeds+ChangeType", "TargetMethod").Invoke(null, null);
                var captured = RuntimeHelpers.GetUninitializedObject(callback.DeclaringType);
                Set(captured, "bedsToAffect", room);
                Set(captured, "ownerType", prison);
                bool Synced()
                {
                    var old = sender.GetValue(null);
                    try
                    {
                        sender.SetValue(null, ally);
                        return (bool)command.Invoke(null, [callback, captured, Array.Empty<object>(), false]);
                    }
                    finally { sender.SetValue(null, old); }
                }
                if (Synced()) throw new Exception("Synchronized prison conversion accepted another colony's adult bed");
                var excluded = New("Verse.ThingDef");
                var excludedProps = New("RimWorld.BuildingProperties");
                Set(excluded, "building", excludedProps);
                Set(bed, "def", excluded);
                var convertible = (IList)Activator.CreateInstance(room.GetType());
                convertible.Add(first);
                foreach (bool crib in new[] { false, true })
                {
                    Set(excludedProps, "bed_humanlike", crib);
                    if (!Room(prison) || !Room(prison, convertible) || !Synced())
                        throw new Exception($"Non-convertible allied bed blocked prison conversion (crib={crib})");
                    var ignored = (IList)Activator.CreateInstance(room.GetType());
                    ignored.Add(bed);
                    var old = sender.GetValue(null);
                    try
                    {
                        sender.SetValue(null, ally);
                        Rule("AlliedBeds+ChangeType", "Prefix").Invoke(null, [ignored, prison]);
                        if (ignored.Count != 0) throw new Exception("Replay retained a non-convertible bed");
                    }
                    finally { sender.SetValue(null, old); }
                }
                Set(bed, "def", def);
                Console.WriteLine("ALLIES bed type command ignores allied animal beds and cribs");
                Set(bed, "factionInt", ally);
                var pending = (IList)Activator.CreateInstance(room.GetType());
                pending.Add(first);
                if (Room(prison, pending)) throw new Exception("Stale room selection changed only some beds");
                owners.Add(worker);
                if (Room(prison, room)) throw new Exception("Room change evicted a newly assigned ally");
                var ownership = New("RimWorld.Pawn_Ownership");
                Set(worker, "ownership", ownership);
                Set(ownership, "pawn", worker);
                Set(ownership, "intOwnedBed", first);
                List(assignment, "uninstalledAssignedPawns");
                Rule("AlliedBeds+PrisonRoom", "Prefix").Invoke(null, [bed, true]);
                if (owners.Contains(worker) || Field(ownership, "intOwnedBed").GetValue(ownership) != first)
                    throw new Exception("Forced prison room conversion left a secondary assignment or removed the main bed");
                Console.WriteLine("ALLIES bed occupants, atomic room changes and forced prison conversion");
            }
            finally
            {
                occupantPatch.UnpatchAll(occupantPatch.Id);
                occupant = null;
            }
            foreach (var kind in new[] { "Prisoner", "Slave" })
            {
                Set(bed, "forOwnerType", Enum.Parse(Field(bed, "forOwnerType").FieldType, kind));
                if (CanClaim(worker) || rest.Invoke(null, [bed, worker, worker]) == own) throw new Exception($"Shared a {kind} bed");
            }
            Console.WriteLine("ALLIES bed access, occupied slots and captive beds");
        }
        finally { child.SetValue(null, previous); }
    }
}
