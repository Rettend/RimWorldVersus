using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class SharedWorkChecks
{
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
        complete.Invoke(null, [building, own, move]);
        if (Field(building, "factionInt").GetValue(building) != ally) throw new Exception("Move changed building owner");
        Console.WriteLine("ALLIES construction access, blueprint completion and reinstall ownership");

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
                                Set(job, "countQueue", new List<int> { 2 });
                                if (!(bool)accept.Invoke(null, [null, own, job]) || queue.Count != (status == "Ally" ? 2 : 1) ||
                                    !queue.Contains(Target(localBuilding)) || name == "PaintBuilding" &&
                                    ((List<int>)Field(job, "countQueue").GetValue(job))[0] != queue.Count)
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
            var bed = New("RimWorld.Building_Bed");
            var props = New("RimWorld.BuildingProperties");
            Set(props, "bed_humanlike", true);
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
            bool Medical(object actor) => (bool)change.Invoke(null, [bed, actor]);
            if (!Medical(own) || !Medical(ally)) throw new Exception("Free allied bed cannot be made medical");
            owners.Add(worker);
            if (Medical(ally)) throw new Exception("Bed owner could evict an allied sleeper with the medical toggle");
            if (!CanClaim(worker) || CanClaim(Colonist(ally))) throw new Exception("Bed owner evicted an allied sleeper");
            owners.Clear();
            owners.Add(Colonist(ally));
            if (CanClaim(worker) || Medical(own)) throw new Exception("Ally could evict a local sleeper");
            owners.Clear();
            foreach (var kind in new[] { "Prisoner", "Slave" })
            {
                Set(bed, "forOwnerType", Enum.Parse(Field(bed, "forOwnerType").FieldType, kind));
                if (rest.Invoke(null, [bed, worker, worker]) == own) throw new Exception($"Shared a {kind} bed");
            }
            Console.WriteLine("ALLIES bed access, occupied slots and captive beds");
        }
        finally { child.SetValue(null, previous); }
    }
}
