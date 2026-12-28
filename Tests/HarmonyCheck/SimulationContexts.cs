using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static partial class DialogSessions
{
    static object threatened;

    static bool BattleThreat(object faction, ref bool __result)
    {
        __result = faction == threatened;
        return false;
    }

    static void CheckSimulation(Assembly game, Assembly mp, object current, object state, object local, object actor)
    {
        Type G(string name) => game.GetType(name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(Type type) => RuntimeHelpers.GetUninitializedObject(type);
        object Call(string type, string method, params object[] args) => AccessTools.Method(M(type), method).Invoke(null, args);
        var factions = Get(Get(current, "worldInt"), "factionManager");
        var client = Get(AccessTools.Field(M("Multiplayer"), "session").GetValue(null), "client");
        var world = Get(state, "worldComp");
        var maps = (IList)Get(state, "mapComps");
        var map = New(G("Verse.Map"));
        var comp = Activator.CreateInstance(M("MultiplayerMapComp"), [map]);
        var data = (IDictionary)Get(comp, "factionData");
        var worlds = (IDictionary)Get(world, "factionData");
        var spectator = New(G("RimWorld.Faction"));
        Set(spectator, "def", Get(local, "def"));
        Set(spectator, "loadID", 99);
        var all = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(local.GetType()));
        foreach (var f in new[] { actor, spectator, local })
        {
            all.Add(f);
            int id = (int)Get(f, "loadID");
            var managers = New(M("FactionMapData"));
            Set(managers, "map", map);
            Set(managers, "factionId", id);
            Set(managers, "zoneManager", New(G("Verse.ZoneManager")));
            data.Add(id, managers);
            var colony = New(M("FactionWorldData"));
            Set(colony, "researchManager", New(G("RimWorld.ResearchManager")));
            worlds.Add(id, colony);
        }

        var harmony = new Harmony("tests.simulation");
        var saved = new Stack<Action>();
        void Change(object obj, string name, object value)
        {
            var field = AccessTools.Field(obj as Type ?? obj.GetType(), name);
            object target = obj is Type ? null : obj;
            var old = field.GetValue(target);
            saved.Push(() => field.SetValue(target, old));
            field.SetValue(target, value is string s ? Enum.Parse(field.FieldType, s) : value);
        }
        void CheckActor(object f)
        {
            int id = (int)Get(f, "loadID");
            Require(Get(factions, "ofPlayer") == f && Get(map, "zoneManager") == Get(data[id], "zoneManager") &&
                Get(current, "researchManager") == Get(worlds[id], "researchManager"), $"wrong managers for {id}");
        }
        void CheckClock()
        {
            object[] paused = [true], rate = [0f];
            Require(!(bool)Call("AsyncTime.TickManagerPausedPatch", "Prefix", paused) && !(bool)paused[0], "simulation paused");
            Call("AsyncTime.TickRateMultiplierPatch", "Postfix", rate);
            Require((float)rate[0] == 1f, "simulation speed");
        }

        var handler = G("Verse.LongEventHandler");
        var command = AccessTools.Field(M("TickPatch"), "currentExecutingCmdType");
        var ticking = AccessTools.Field(M("AsyncTime.AsyncWorldTimeComp"), "tickingWorld");
        var rand = AccessTools.Property(G("Verse.Rand"), "StateCompressed");
        var initial = rand.GetValue(null);
        maps.Add(comp);
        try
        {
            Change(client, "<State>k__BackingField", "ClientPlaying");
            Change(factions, "allFactions", all);
            Change(world, "spectatorFaction", spectator);
            Change(state, "myFaction", local);
            Change(current, "researchManager", Get(worlds[Get(local, "loadID")], "researchManager"));
            Change(G("Verse.Current"), "programStateInt", "Playing");
            Change(G("Verse.UnityData"), "mainThreadId", Environment.CurrentManagedThreadId);
            Change(handler, "currentEvent", null);
            Change(M("TickPatch"), command.Name, null);
            Change(ticking.DeclaringType, ticking.Name, false);
            AccessTools.Method(comp.GetType(), "SetFaction").Invoke(comp, [local]);

            var queue = AccessTools.Method(handler, "QueueLongEvent",
                [typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action)]);
            var finish = AccessTools.Method(handler, "ExecuteWhenFinished");
            harmony.Patch(finish, prefix: new HarmonyMethod(M("Patches.LongEventSimulation"), "Prefix"));
            harmony.Patch(queue, prefix: new HarmonyMethod(M("Patches.MarkLongEvents"), "Prefix"));
            var events = AccessTools.Field(handler, "eventQueue").GetValue(null);
            object Queue(Action body, Action callback = null)
            {
                queue.Invoke(null, [body, "GeneratingMap", true, null, true, false, callback]);
                return AccessTools.Method(events.GetType(), "Dequeue").Invoke(events, []);
            }
            Action Body(object entry) => (Action)Get(entry, "eventAction");
            bool Marked(object entry) => (bool)Call("Patches.MarkLongEvents", "IsTickMarked", Body(entry));
            var deferred = (List<Action>)AccessTools.Field(handler, "toExecuteWhenFinished").GetValue(null);
            var results = new List<int>();
            Action finished = () =>
            {
                CheckActor(actor);
                CheckClock();
                results.Add((int)AccessTools.Property(G("Verse.Rand"), "Int").GetValue(null));
            };
            var generated = Activator.CreateInstance(M("MultiplayerMapComp"), [New(G("Verse.Map"))]);
            Set(generated, "factionData", data);
            int callbacks = 0;
            command.SetValue(null, Enum.ToObject(Nullable.GetUnderlyingType(command.FieldType), 1));
            CheckClock();
            Call("FactionContext", "Push", actor, true);
            var entry = Queue(() =>
            {
                CheckActor(actor);
                CheckClock();
                var tile = Activator.CreateInstance(G("RimWorld.Planet.PlanetTile"));
                Require(Call("Factions.MapGenFactionPatch", "GetFactionAt", tile) == actor, "encounter without a map owner");
                maps.Add(generated);
                AccessTools.Method(generated.GetType(), "SetFaction").Invoke(generated, [actor]);
                finish.Invoke(null, [finished]);
            }, () =>
            {
                CheckActor(actor);
                CheckClock();
                callbacks++;
                throw new InvalidOperationException("test callback");
            });
            var failed = Queue(() => throw new InvalidOperationException("test action"));
            Call("FactionContext", "Pop");
            command.SetValue(null, null);
            Require(Marked(entry) && !(bool)Get(entry, "doAsynchronously"), "command marker or synchronous execution");
            var expected = rand.GetValue(null);
            Change(handler, "currentEvent", entry);
            CheckClock();
            Body(entry)();
            CheckActor(local);
            Require(Get(generated, "selected") == data[Get(local, "loadID")], "new map kept actor managers");
            maps.Remove(generated);
            Require(callbacks == 0, "callback also appended to synchronous action");
            var pending = deferred.Single();
            Change(handler, "currentEvent", null);
            deferred.Clear();
            rand.SetValue(null, 123UL);
            pending();
            Require(rand.GetValue(null).Equals(123UL), "finished action changed ambient random state");
            rand.SetValue(null, expected);
            pending();
            Require(results.Count == 2 && results[0] == results[1], "finished action used ambient seed");
            CheckActor(local);
            foreach (var run in new[] { (Action)Get(entry, "callback"), Body(failed) })
            {
                try { run(); throw new Exception("exception lost"); }
                catch (InvalidOperationException e) when (e.Message.StartsWith("test ")) { }
                CheckActor(local);
                Require(expected.Equals(rand.GetValue(null)), "seed leaked after failure");
            }
            Require(callbacks == 1 && (bool)Call("Multiplayer", "get_InInterface"), "callback count or simulation scope");

            ticking.SetValue(null, true);
            Call("FactionContext", "Push", spectator, true);
            var neutral = Queue(() => CheckActor(spectator));
            Call("FactionContext", "Push", actor, true);
            var arrival = Queue(() => CheckActor(actor));
            Call("FactionContext", "Pop");
            Call("FactionContext", "Pop");
            ticking.SetValue(null, false);
            Require(Marked(neutral) && Marked(arrival) && (bool)Get(arrival, "doAsynchronously"), "world tick marker");
            Body(neutral)();
            Body(arrival)();
            CheckActor(local);
            Change(M("ConstantTicker"), "ticking", true);
            Require(Call("Patches.LongEventSimulation", "get_Actor") == spectator, "unscoped tick captured local player");
            Change(M("ConstantTicker"), "ticking", false);
            Change(M("AsyncTimeComp"), "tickingMap", map);
            CheckClock();
            Change(M("AsyncTimeComp"), "tickingMap", null);
            Change(handler, "currentEvent", arrival);
            Set(arrival, "callback", Get(entry, "callback"));
            try { Call("Patches.PatchUpdateCurrentAsynchronousEventCleanUpOrder", "ReorderCleanupCode"); }
            catch (TargetInvocationException e) when (e.InnerException?.Message == "test callback") { }
            Require(callbacks == 2 && AccessTools.Field(handler, "currentEvent").GetValue(null) == null, "failed async callback can repeat");
            CheckActor(local);
            Require(!Marked(Queue(() => { })), "UI event marked");
            Change(G("Verse.Current"), "programStateInt", "MapInitializing");
            CheckClock();
            Change(G("Verse.Current"), "programStateInt", "Playing");
            Change(current, "currentMapIndex", (sbyte)0);
            Require((bool)Call("AsyncTime.TickManagerPausedPatch", "Prefix", false), "missing clock should use vanilla");
            var drawing = New(G("Verse.Pawn"));
            Set(drawing, "mapIndexOrState", (sbyte)0);
            Change(M("AsyncTime.PreDrawCalcMarker"), "calculating", drawing);
            object[] uiRate = [3f];
            Call("AsyncTime.TickRateMultiplierPatch", "Postfix", uiRate);
            Require((float)uiRate[0] == 3f, "missing draw clock should preserve the UI rate");
            Console.WriteLine("SIMULATION command, spectator, arrival, callback, cleanup, map generation and missing clock");

            var pawns = Activator.CreateInstance(G("Verse.MapPawns"), [map]);
            Set(map, "mapPawns", pawns);
            harmony.Patch(AccessTools.Method(pawns.GetType(), "FreeHumanlikesSpawnedOfFaction"),
                transpiler: new HarmonyMethod(typeof(DialogSessions), nameof(NoExpansions)));
            var target = AccessTools.Method(G("RimWorld.GenHostility"), "AnyHostileActiveThreatTo",
                [map.GetType(), actor.GetType(), typeof(bool), typeof(bool)]);
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(DialogSessions), nameof(BattleThreat)));
            Array Colonies() => (Array)Call("Factions.Battlefield", "Colonies", map);
            bool Clear() => (bool)Call("Factions.Battlefield", "Clear", map, Colonies(), false, false);
            Require(!Clear(), "empty battlefield awarded");
            foreach (var f in all)
            {
                var pawn = New(G("Verse.Pawn"));
                var def = New(G("Verse.ThingDef"));
                var race = New(G("Verse.RaceProperties"));
                Set(race, "intelligence", Enum.ToObject(G("Verse.Intelligence"), 2));
                Set(def, "race", race);
                Set(pawn, "def", def);
                Set(pawn, "factionInt", f);
                ((IList)AccessTools.Method(pawns.GetType(), "SpawnedPawnsInFaction").Invoke(pawns, [f])).Add(pawn);
            }
            Require(Colonies().Cast<object>().SequenceEqual(new[] { local, actor }), "battlefield participants or order");
            foreach (var f in all)
            {
                threatened = f;
                Require(Clear() == (f == spectator), "threat to one colony or unrelated spectator");
            }
            Console.WriteLine("SIMULATION battlefield empty, two colonies, asymmetric threats and spectator");
            var defender = New(G("RimWorld.Faction"));
            Set(defender, "def", New(G("RimWorld.FactionDef")));
            var relations = (IList)Activator.CreateInstance(AccessTools.Field(defender.GetType(), "relations").FieldType);
            Set(defender, "relations", relations);
            foreach (var f in new[] { local, actor })
                relations.Add(Activator.CreateInstance(G("RimWorld.FactionRelation"),
                    [f, Enum.Parse(G("RimWorld.FactionRelationKind"), f == actor ? "Hostile" : "Neutral")]));
            var raiders = (IEnumerable)Call("Factions.Battlefield", "Raiders", map, defender);
            Require(raiders.Cast<object>().Single() == actor, "neutral visitors credited for raid");
            ((IList)AccessTools.Method(pawns.GetType(), "SpawnedPawnsInFaction").Invoke(pawns, [actor])).Clear();
            object[] defeat = [map, defender, true];
            Require(!(bool)Call("Factions.SettlementDefenders", "Prefix", defeat) && !(bool)defeat[2], "base fell after attackers left");
            Console.WriteLine("SIMULATION neutral visitors and withdrawn raiders");
        }
        finally
        {
            threatened = null;
            harmony.UnpatchAll(harmony.Id);
            rand.SetValue(null, initial);
            while (saved.Count > 0) saved.Pop()();
            maps.Remove(comp);
            worlds.Clear();
        }
    }
}
