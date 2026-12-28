using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class ColonyChecks
{
    internal static void Quests(Assembly game, Assembly mp)
    {
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        var state = RuntimeHelpers.GetUninitializedObject(Client("MultiplayerGame"));
        var lookup = AccessTools.Method(Client("Factions.ColonyQuestCache"), "For");
        var def = New("RimWorld.QuestScriptDef");
        var map = New("Verse.Map");
        var a = New("RimWorld.Faction");
        var b = New("RimWorld.Faction");
        object Cache(object target, object faction) => lookup.Invoke(null, [state, def, target, faction]);
        var first = Cache(map, a);
        if (Cache(map, b) == first || Cache(New("Verse.Map"), a) == first || Cache(null, a) == first ||
            Cache(map, null) == first || Cache(map, a) != first)
            throw new Exception("Quest eligibility cache leaked or lost a context");

        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        var existing = New("RimWorld.Quest");
        Set(existing, "root", def);
        Set(existing, "appearanceTick", 50000);
        var next = New("RimWorld.QuestScriptDef");
        var incident = New("RimWorld.IncidentDef");
        Set(incident, "questScriptDef", def);
        var props = New("RimWorld.StorytellerCompProperties_SingleOnceFixed");
        Set(props, "incident", incident);
        var comp = New("RimWorld.StorytellerComp_SingleOnceFixed");
        Set(comp, "props", props);
        var blocks = AccessTools.Method(Client("Factions.ColonyQuestLimits+FixedDayQuests"), "Blocks");
        var comps = (IList)Activator.CreateInstance(blocks.GetParameters()[3].ParameterType);
        bool Blocks(object root, int tick) => (bool)blocks.Invoke(null, [existing, root, tick, comps]);
        if (Blocks(next, 50000)) throw new Exception("Unrelated quest delayed fixed-day offer");
        comps.Add(comp);
        if (!Blocks(next, 229999) || Blocks(next, 230000) || !Blocks(def, 230000))
            throw new Exception("Fixed-day quest cooldown or uniqueness failed");

        var ownership = Client("Factions.ColonyOwnership");
        var records = Activator.CreateInstance(ownership, [null]);
        var set = AccessTools.Method(ownership, "Set");
        var owner = Activator.CreateInstance(set.GetParameters()[1].ParameterType, ["Founder", 0UL, false]);
        int Joined(int id) => (int)AccessTools.Method(ownership, "JoinedTick").Invoke(records, [id]);
        set.Invoke(records, [1, owner, null]);
        if (Joined(1) != 0) throw new Exception("Legacy founder acquired a join date");
        set.Invoke(records, [1, owner, 200000]);
        var rollback = (Action)AccessTools.Method(ownership, "Snapshot").Invoke(records, []);
        set.Invoke(records, [1, owner, null]);
        set.Invoke(records, [2, owner, 400000]);
        if (Joined(1) != 200000 || Joined(2) != 400000) throw new Exception("Founding date lost on owner update");
        rollback();
        if (Joined(1) != 200000 || Joined(2) != 0) throw new Exception("Founding date survived rollback");
        Console.WriteLine("COLONIES quest cache isolation, fixed-day spacing, founder dates and rollback");
    }

    internal static void Orders(Assembly game, Assembly mp, object state, object a, object b)
    {
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        object Init(object obj, string name)
        {
            var field = AccessTools.Field(obj.GetType(), name);
            var value = Activator.CreateInstance(field.FieldType);
            field.SetValue(obj, value);
            return value;
        }
        object Call(string type, string name, params object[] args) =>
            AccessTools.Method(Client("Factions." + type), name).Invoke(null, args);
        var current = AccessTools.Field(game.GetType("Verse.Current"), "gameInt");
        var actor = AccessTools.Field(Client("TickPatch"), "currentExecutingCmdFaction");
        var previous = current.GetValue(null);
        var previousActor = actor.GetValue(null);
        try
        {
            actor.SetValue(null, a);
            var context = New("Verse.Game");
            current.SetValue(null, context);
            Init(context, "maps");
            var world = New("RimWorld.Planet.World");
            Set(context, "worldInt", world);
            var manager = New("RimWorld.FactionManager");
            Set(world, "factionManager", manager);
            Set(manager, "ofPlayer", a);
            Set(a, "loadID", 1);
            Set(b, "loadID", 2);
            var players = (IList)Init(manager, "allFactions");
            players.Add(a);
            players.Add(b);
            Set(state, "worldComp", RuntimeHelpers.GetUninitializedObject(Client("MultiplayerWorldComp")));

            var quest = New("RimWorld.Quest");
            Set(quest, "id", 42);
            var quests = New("RimWorld.QuestManager");
            Set(context, "questManager", quests);
            ((IList)Init(quests, "allQuests")).Add(quest);
            Call("FactionExtensions", "RecordOwner", quest, b);

            var active = (IList)Init(quests, "activeQuests");
            var root = New("RimWorld.QuestScriptDef");
            Set(root, "defName", "EndGame_RoyalAscent");
            var leader = New("Verse.Pawn");
            Set(leader, "def", New("Verse.ThingDef"));
            Set(leader, "mapIndexOrState", (sbyte)-1);
            var health = New("Verse.Pawn_HealthTracker");
            Set(health, "healthState", Enum.Parse(game.GetType("Verse.PawnHealthState"), "Mobile"));
            Set(leader, "health", health);
            Set(b, "leader", leader);
            foreach (var faction in new[] { a, b })
                Set(faction, "kidnapped", Activator.CreateInstance(game.GetType("RimWorld.KidnappedPawnsTracker"), [faction]));
            var alive = Init(Init(world, "worldPawns"), "pawnsAlive");
            alive.GetType().GetMethod("Add").Invoke(alive, [leader]);
            object Offer()
            {
                var offer = New("RimWorld.Quest");
                Set(offer, "root", root);
                Set(offer, "acceptanceTick", -1);
                Set(offer, "acceptanceExpireTick", -1);
                var bedroom = New("RimWorld.QuestPart_RequirementsToAcceptBedroom");
                ((IList)Init(bedroom, "targetPawns")).Add(leader);
                ((IList)Init(offer, "parts")).Add(bedroom);
                active.Add(offer);
                return offer;
            }
            var first = Offer();
            var second = Offer();
            bool Busy() => (bool)Call("QuestAcceptance", "StellarchBusy", second);
            if (Busy()) throw new Exception("Competing offers blocked a free stellarch");
            Set(first, "acceptanceTick", 123);
            if (!Busy()) throw new Exception("Second colony could accept an ongoing royal visit");
            active.Remove(first);
            Set(leader, "holdingOwner", Activator.CreateInstance(game.GetType("Verse.ThingOwner`1")
                .MakeGenericType(game.GetType("Verse.Thing")), [New("RimWorld.Planet.Caravan")]));
            if (!Busy()) throw new Exception("Stellarch in transit counted as free");
            Set(leader, "holdingOwner", null);
            if (Busy()) throw new Exception("Stellarch stayed blocked after returning");
            Console.WriteLine("COLONIES competing Royal Ascent offers, transit and release");

            var engine = New("RimWorld.Building_GravEngine");
            Set(engine, "questTags", new List<string> { "Quest42.gravEngine" });
            var mini = New("RimWorld.MinifiedThing");
            var things = game.GetType("Verse.Thing");
            var contents = Activator.CreateInstance(game.GetType("Verse.ThingOwner`1").MakeGenericType(things), [mini]);
            ((IList)AccessTools.Field(contents.GetType(), "innerList").GetValue(contents)).Add(engine);
            Set(mini, "innerContainer", contents);
            foreach (var target in new[] { engine, mini })
            {
                if ((bool)Call("ProtectBuildingOrders", "Prefix", target) || !(bool)Call("ColonyGravEngine", "Foreign", target))
                    throw new Exception("Quest engine can be claimed, deconstructed or uninstalled by an ally");
                actor.SetValue(null, b);
                if (!(bool)Call("ProtectBuildingOrders", "Prefix", target) || (bool)Call("ColonyGravEngine", "Foreign", target))
                    throw new Exception("Quest engine orders denied to owner");
                actor.SetValue(null, a);
            }
            if ((bool)Call("ProtectBuildings", "Prefix", engine, a, null) ||
                !(bool)Call("ProtectBuildings", "Prefix", engine, b, null))
                throw new Exception("Wrong quest engine owner");

            var gameComp = AccessTools.Field(state.GetType(), "gameComp").GetValue(state);
            Set(gameComp, "sharedFinds", true);
            if ((bool)Call("ColonyGravEngine", "Foreign", engine) || !(bool)Call("ProtectBuildings", "Prefix", engine, a, null))
                throw new Exception("Shared quest engine cannot be claimed by every colony");
            Set(engine, "factionInt", b);
            if (!(bool)Call("ColonyGravEngine", "Foreign", engine)) throw new Exception("Claimed shared engine has no owner");
            Set(engine, "factionInt", null);
            Set(gameComp, "sharedFinds", false);

            var engines = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(things));
            engines.Add(engine);
            if ((bool)Call("GravshipWarning", "HasEngine", engines)) throw new Exception("Foreign gravship warning");
            var own = New("RimWorld.Building_GravEngine");
            Set(own, "factionInt", a);
            engines.Add(own);
            var pawn = New("Verse.Pawn");
            Set(pawn, "factionInt", a);
            Set(pawn, "def", New("Verse.ThingDef"));
            // Reflection would run the engine's texture initializer outside the game.
            var field = AccessTools.Field(own.GetType(), "pawnsToBoard");
            var board = Activator.CreateInstance(field.FieldType);
            Expression.Lambda<Action>(Expression.Assign(Expression.Field(Expression.Constant(own), field),
                Expression.Constant(board))).Compile()();
            board.GetType().GetMethod("Add").Invoke(board, [pawn]);
            if (Call("ColonyBoarding", "Assigned", engines, pawn) != own || !(bool)Call("GravshipWarning", "HasEngine", engines))
                throw new Exception("Missed second colony's gravship");

            var map = New("Verse.Map");
            var job = New("Verse.AI.Job");
            var driver = New("RimWorld.JobDriver_BoardOrLeaveGravship");
            Call("ColonyBoarding", "Bind", job, own);
            Set(driver, "job", job);
            ((IList)Init(context, "maps")).Add(map);
            Set(own, "mapIndexOrState", (sbyte)0);
            board.GetType().GetMethod("Clear").Invoke(board, []);
            if (Call("ColonyBoarding", "ForDriver", map, driver) != own)
                throw new Exception("Boarding job lost the launching engine");
            Init(context, "maps");
            var comp = Activator.CreateInstance(Client("MultiplayerMapComp"), [map]);
            ((IList)Init(state, "mapComps")).Add(comp);
            var data = RuntimeHelpers.GetUninitializedObject(Client("FactionMapData"));
            var zones = New("Verse.ZoneManager");
            Set(zones, "map", map);
            Set(data, "zoneManager", zones);
            Set(data, "colony", b);
            ((IDictionary)Init(comp, "factionData")).Add(2, data);
            var fishing = New("RimWorld.Zone_Fishing");
            Set(fishing, "zoneManager", zones);
            bool Field(string member) => (bool)Call("CommandOwnership", "Field", fishing, "RimWorld.Zone_Fishing/" + member);
            foreach (var name in new[] { "targetCount", "repeatCount", "unpauseAtCount", "pauseWhenSatisfied", "repeatMode", "targetPopulationPct" })
                if (!Field(name)) throw new Exception($"Ally cannot edit fishing field {name}");
            if (Field("label")) throw new Exception("Allied fishing granted unrelated edits");
            Research(game, mp, a, b);
            if (Field("repeatMode")) throw new Exception("Neutral colony can edit fishing");
            Console.WriteLine("COLONIES quest engines, minified orders, boarding, warnings, fishing and research timing");
        }
        finally
        {
            actor.SetValue(null, previousActor);
            current.SetValue(null, previous);
        }
    }

    static int merges;
    static bool CountMerge() { merges++; return false; }
    static bool Skip() => false;

    static void Research(Assembly game, Assembly mp, object a, object b)
    {
        Type Type(string name) => mp.GetType("Multiplayer.Client.Factions." + name, true);
        var relations = Type("PlayerRelations");
        var instance = Activator.CreateInstance(relations, [null]);
        var set = AccessTools.Method(Type("RelationOffers"), "Set");
        var kind = game.GetType("RimWorld.FactionRelationKind");
        var neutral = Enum.Parse(kind, "Neutral");
        set.Invoke(null, [a, b, neutral]);
        var groups = AccessTools.Method(relations, "Groups").Invoke(null, []);
        AccessTools.Method(groups.GetType(), "Choose").Invoke(groups, [1, 2, Enum.Parse(kind, "Ally")]);
        var changes = AccessTools.Method(groups.GetType(), "Changes").Invoke(groups, []);
        var arrived = AccessTools.Method(relations, "Arrived");
        var apply = AccessTools.Method(relations, "Apply");
        var harmony = new Harmony("versus.checks.research");
        merges = 0;
        try
        {
            foreach (var method in new[] { "Refresh", "Notify" })
                harmony.Patch(AccessTools.Method(relations, method), prefix: new HarmonyMethod(typeof(ColonyChecks), nameof(Skip)));
            harmony.Patch(AccessTools.Method(Type("AlliedResearch"), "Merge"), prefix: new HarmonyMethod(typeof(ColonyChecks), nameof(CountMerge)));
            apply.Invoke(instance, [groups, true, false, null]);
            arrived.Invoke(null, [null]);
            if (merges != 0) throw new Exception("Research merged before founding succeeded");
            arrived.Invoke(null, [changes]);
            if (merges != 1) throw new Exception("Founding did not merge research exactly once");
            apply.Invoke(instance, [groups, false, false, null]);
            if (merges != 2) throw new Exception("Ordinary alliance did not merge research immediately");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            set.Invoke(null, [a, b, neutral]);
        }
    }
}
