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

    static object lostColony;
    static bool Survivors(object __0, ref bool __result)
    {
        __result = __0 == lostColony;
        return false;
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

            var objects = Init(world, "worldObjects");
            var spawned = AccessTools.Field(objects.GetType(), "worldObjectsHashSet").GetValue(objects);
            object Caravan(object faction, int id)
            {
                var caravan = New("RimWorld.Planet.Caravan");
                Set(caravan, "ID", id);
                Set(caravan, "factionInt", faction);
                Set(caravan, "pather", Activator.CreateInstance(game.GetType("RimWorld.Planet.Caravan_PathFollower"), [caravan]));
                spawned.GetType().GetMethod("Add").Invoke(spawned, [caravan]);
                return caravan;
            }
            var follower = Caravan(a, 1);
            var ally = Caravan(b, 2);
            var path = AccessTools.Field(ally.GetType(), "pather").GetValue(ally);
            Set(path, "moving", true);
            bool CanFollow() => (bool)Call("TravelGroups", "CanFollow", follower, ally);
            if (!CanFollow()) throw new Exception("Cannot join a moving ally");
            var approach = Activator.CreateInstance(Client("Factions.JoinCaravan"));
            Set(approach, "target", Caravan(a, 3));
            Set(path, "arrivalAction", approach);
            if (CanFollow()) throw new Exception("An approaching caravan can lead a second group");

            var program = AccessTools.Field(game.GetType("Verse.Current"), "programStateInt");
            var before = program.GetValue(null);
            var priorIdeos = AccessTools.Field(a.GetType(), "ideos").GetValue(a);
            try
            {
                program.SetValue(null, Enum.Parse(program.FieldType, "Playing"));
                var ideos = New("RimWorld.IdeoManager");
                Set(world, "ideoManager", ideos);
                var live = New("RimWorld.Ideo");
                var draft = New("RimWorld.Ideo");
                ((IList)Init(ideos, "ideos")).Add(live);
                Set(Init(a, "ideos"), "primaryIdeo", live);
                foreach (var ideo in new[] { live, draft })
                {
                    Set(ideo, "fluid", true);
                    Set(Init(ideo, "development"), "points", 10);
                    Init(ideo, "precepts");
                }
                var foundation = New("RimWorld.IdeoFoundation_Deity");
                Set(foundation, "def", New("RimWorld.IdeoFoundationDef"));
                Set(draft, "foundation", foundation);
                Set(draft, "style", New("RimWorld.IdeoStyleTracker"));
                var apply = AccessTools.Method(game.GetType("RimWorld.IdeoDevelopmentUtility"), "ApplyChangesToIdeo");
                bool CanApply() => (bool)Call("CommandOwnership", "Method", apply, null, new[] { live, draft }, false);
                if (!CanApply()) throw new Exception("Own reform denied");
                actor.SetValue(null, b);
                if (CanApply()) throw new Exception("Foreign reform accepted");
                actor.SetValue(null, a);
                var livePrecepts = (IList)AccessTools.Field(live.GetType(), "precepts").GetValue(live);
                var draftPrecepts = (IList)AccessTools.Field(draft.GetType(), "precepts").GetValue(draft);
                var ritualDef = New("RimWorld.PreceptDef");
                var original = New("RimWorld.Precept_Ritual");
                var edited = New("RimWorld.Precept_Ritual");
                foreach (var precept in new[] { original, edited })
                {
                    Set(precept, "def", ritualDef);
                    Set(precept, "ideo", precept == original ? live : draft);
                    Set(precept, "ID", 80);
                }
                livePrecepts.Add(original);
                draftPrecepts.Add(edited);
                if (!(bool)Call("ColonyIdeology", "Allowed", original, a) ||
                    (bool)Call("ColonyIdeology", "Allowed", original, b))
                    throw new Exception("Ritual ownership disagrees with primary ideology");
                Set(edited, "ID", 81);
                if (CanApply()) throw new Exception("Foreign precept ID accepted");
                Set(edited, "ID", 80);
                Set(original, "abilityOnCooldownUntilTick", 888);
                var removed = New("RimWorld.Precept_RoleSingle");
                var guide = New("Verse.Pawn");
                var abilities = New("RimWorld.Pawn_AbilityTracker");
                Set(guide, "abilities", abilities);
                var assignment = New("RimWorld.IdeoRoleInstance");
                Set(assignment, "pawn", guide);
                Set(removed, "chosenPawn", assignment);
                livePrecepts.Add(removed);
                Call("IdeoOwnership", "Prepare", live, draft);
                if (!(bool)AccessTools.Field(abilities.GetType(), "allAbilitiesCachedDirty").GetValue(abilities))
                    throw new Exception("Reforming left the old guide's abilities cached");
                livePrecepts.Remove(removed);
                if ((int)AccessTools.Field(edited.GetType(), "abilityOnCooldownUntilTick").GetValue(edited) != 888)
                    throw new Exception("Reform lost the live ritual cooldown");
                Init(original, "obligationTriggers");
                Init(edited, "obligationTriggers");
                var activeRites = (IList)Init(original, "activeObligations");
                var obligation = New("RimWorld.RitualObligation");
                activeRites.Add(obligation);
                Set(edited, "name", "Renamed");
                Set(edited, "ideo", live);
                Call("ReformReferences", "Retain", original, edited);
                Set(edited, "ideo", draft);
                if (AccessTools.Field(original.GetType(), "activeObligations").GetValue(original) != activeRites ||
                    activeRites[0] != obligation || (string)AccessTools.Field(original.GetType(), "name").GetValue(original) != "Renamed")
                    throw new Exception("Ritual edit broke the ongoing ceremony's obligation");
                var relic = New("RimWorld.Precept_Relic");
                var renamed = New("RimWorld.Precept_Relic");
                Set(renamed, "name", "New chalice");
                Call("ReformReferences", "Retain", relic, renamed);
                if ((string)AccessTools.Field(relic.GetType(), "name").GetValue(relic) != "New chalice")
                    throw new Exception("Relic hunt retained an obsolete name");
                Set(draft, "development", New("RimWorld.IdeoDevelopmentTracker"));
                Set(AccessTools.Field(draft.GetType(), "development").GetValue(draft), "reformCount", 1);
                if (CanApply()) throw new Exception("Stale reform accepted");
                Console.WriteLine("COLONIES owner, foreign and stale reform commands");
            }
            finally
            {
                program.SetValue(null, before);
                Set(a, "ideos", priorIdeos);
                actor.SetValue(null, a);
            }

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
            var history = (IList)AccessTools.Field(quests.GetType(), "allQuests").GetValue(quests);
            Set(context, "tickManager", New("Verse.TickManager"));
            Init(AccessTools.Field(state.GetType(), "worldComp").GetValue(state), "factionData");
            if (AccessTools.Field(state.GetType(), "mapComps").GetValue(state) == null) Init(state, "mapComps");
            var wimp = New("RimWorld.QuestScriptDef");
            var deserter = New("RimWorld.QuestScriptDef");
            Set(wimp, "defName", "Intro_Wimp");
            Set(deserter, "defName", "Intro_Deserter");

            bool Taken(object def) => (bool)Call("SharedIntroQuests", "Taken", def);
            bool Blocked(object def) => (bool)Call("SharedIntroQuests", "BlocksOffer", def);

            object Intro(object def, object owner, int id)
            {
                var intro = New("RimWorld.Quest");
                Set(intro, "id", id);
                Set(intro, "root", def);
                Set(intro, "acceptanceTick", -1);
                Set(intro, "acceptanceExpireTick", -1);
                Init(intro, "parts");
                Call("FactionExtensions", "RecordOwner", intro, owner);
                history.Add(intro);
                return intro;
            }

            var introA = Intro(wimp, a, 101);
            var introB = Intro(deserter, b, 102);

            if (Taken(wimp) || Taken(deserter))
                throw new Exception("Unaccepted introduction claimed globally");

            if (!Blocked(wimp) || Blocked(deserter))
                throw new Exception("Introduction offer blocked the wrong colony");

            Set(introA, "ended", true);
            Set(introA, "endOutcome", Enum.Parse(game.GetType("RimWorld.QuestEndOutcome"), "InvalidPreAcceptance"));

            if (Taken(wimp) || !Blocked(wimp))
                throw new Exception("Lost introduction did not consume only its owner's opportunity");

            Set(manager, "ofPlayer", b);
            try
            {
                if (Blocked(wimp) || !Blocked(deserter))
                    throw new Exception("Lost introduction blocked another colony");

                var competing = Intro(deserter, a, 103);
                var otherQuest = Intro(wimp, b, 104);
                var letters = (IList)Init(Init(context, "letterStack"), "letters");
                var withdrawn = New("Verse.StandardLetter");
                var unrelated = New("Verse.StandardLetter");
                Set(withdrawn, "quest", competing);
                Set(unrelated, "quest", otherQuest);
                letters.Add(withdrawn);
                letters.Add(unrelated);
                Set(introB, "acceptanceTick", 123);
                Call("SharedIntroQuests", "WithdrawOthers", introB);
                string StateOf(object offer) => AccessTools.PropertyGetter(offer.GetType(), "State").Invoke(offer, null).ToString();
                if (StateOf(competing) != "EndedInvalid" || StateOf(otherQuest) != "NotYetAccepted" ||
                    StateOf(introB) != "Ongoing" || AccessTools.Field(manager.GetType(), "ofPlayer").GetValue(manager) != b)
                    throw new Exception("Competing intro withdrawal changed the wrong offer or faction");
                if (letters.Count != 1 || letters[0] != unrelated)
                    throw new Exception("Withdrawing an introduction must dismiss only its offer letter");
                history.Remove(competing);
                history.Remove(otherQuest);
                if (!Taken(deserter) || Taken(wimp))
                    throw new Exception("Introduction claims are not independent");

                Set(introB, "ended", true);
                Set(introB, "endOutcome", Enum.Parse(game.GetType("RimWorld.QuestEndOutcome"), "Fail"));

                if (!Taken(deserter))
                    throw new Exception("Failed accepted introduction became available again");
            }
            finally
            {
                Set(manager, "ofPlayer", a);
            }

            if (!Blocked(deserter))
                throw new Exception("Accepted introduction did not block another colony");

            Set(gameComp, "sharedFinds", false);
            if (Taken(deserter) || Blocked(deserter) || Blocked(wimp))
                throw new Exception("Introduction restrictions remained active with sharing disabled");

            Set(gameComp, "sharedFinds", true);
            history.Remove(introA);
            history.Remove(introB);

            Console.WriteLine("COLONIES introduction ownership, independent claims, failure and option toggle");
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
            var worldComp = AccessTools.Field(state.GetType(), "worldComp").GetValue(state);
            var colonies = (IDictionary)Init(worldComp, "factionData");
            colonies.Add(1, null);
            var facility = New("Verse.Building");
            Set(facility, "factionInt", b);
            var links = New("RimWorld.CompAffectedByFacilities");
            Set(links, "parent", own);
            bool Links() => (bool)Call("GravshipFacilities+FacilityLink", "Prefix", links, facility);
            if (!Links()) throw new Exception("Single colony facility behavior changed");
            colonies.Add(2, null);
            if (Links()) throw new Exception("Allied facility linked to another engine");
            var engineDef = New("Verse.ThingDef");
            Set(own, "def", engineDef);
            var linking = new object[] { links, null };
            Call("GravshipFacilities+Linking", "Prefix", linking);
            try
            {
                var tank = New("Verse.Building");
                Set(tank, "factionInt", a);
                var firstCandidate = new[] { facility, tank }.FirstOrDefault(candidate =>
                    (bool)Call("GravshipFacilities+Candidate", "Prefix", candidate, engineDef));
                if (firstCandidate != tank) throw new Exception("Foreign tank exhausted maxSimultaneous");
            }
            finally { Call("GravshipFacilities+Linking", "Finalizer", linking[1]); }
            Set(links, "parent", engine);
            if (!Links()) throw new Exception("Quest engine refused its colony's facility");
            Set(engine, "factionInt", a);
            if (Links()) throw new Exception("Claimed engine kept previous facilities");
            Set(facility, "factionInt", a);
            if (!Links()) throw new Exception("Claimed facility failed to reconnect");
            Set(engine, "factionInt", null);
            Console.WriteLine("COLONIES gravship facility isolation, quest owner, claims and single colony fallback");

            var eliminated = (List<int>)Init(worldComp, "eliminatedOwners");
            var ownership = Activator.CreateInstance(Client("Factions.ColonyOwnership"), [world]);
            ((IList)Init(world, "components")).Add(ownership);
            var diplomacy = Activator.CreateInstance(Client("Factions.PlayerRelations"), [world]);
            var reconcile = AccessTools.Method(diplomacy.GetType(), "RemoveEliminated");
            var pass = new Harmony("tests.versus.revival");
            void Relation(string kind) => Call("RelationOffers", "Set", a, b,
                Enum.Parse(game.GetType("RimWorld.FactionRelationKind"), kind));
            try
            {
                Relation("Neutral");
                pass.Patch(AccessTools.Method(Client("Factions.FactionElimination"), "IsEliminated"),
                    prefix: new HarmonyMethod(typeof(ColonyChecks), nameof(Survivors)));
                lostColony = b;
                reconcile.Invoke(diplomacy, [null]);
                if (!eliminated.SequenceEqual([2]) || (bool)Call("BuildingAccess", "Living", b))
                    throw new Exception("Eliminated colony still owns protected property");
                var restore = (Action)AccessTools.Method(diplomacy.GetType(), "Snapshot").Invoke(diplomacy, []);
                lostColony = null;
                reconcile.Invoke(diplomacy, [null]);
                if (eliminated.Count != 0 || !(bool)Call("BuildingAccess", "Living", b) ||
                    !(bool)Call("ColonyProperty", "Protected", b, a) ||
                    AccessTools.Method(b.GetType(), "RelationKindWith").Invoke(b, [a]).ToString() != "Neutral")
                    throw new Exception("Revival failed to restore neutral property protection");
                eliminated.Add(1);
                restore();
                var restored = (List<int>)AccessTools.Field(worldComp.GetType(), "eliminatedOwners").GetValue(worldComp);
                if (!restored.SequenceEqual([2])) throw new Exception("Creation rollback lost eliminated owners");
                var set = AccessTools.Method(ownership.GetType(), "Set");
                set.Invoke(ownership, [2, Activator.CreateInstance(set.GetParameters()[1].ParameterType, ["Former", 0UL, true]), null]);
                reconcile.Invoke(diplomacy, [null]);
                if (!restored.SequenceEqual([2])) throw new Exception("Retired colony regained property");
            }
            finally
            {
                pass.UnpatchAll(pass.Id);
                lostColony = null;
                Relation("Ally");
                Init(worldComp, "eliminatedOwners");
                Init(world, "components");
            }
            Console.WriteLine("COLONIES elimination, resurrection, retirement and creation rollback");
            var animal = New("Verse.Pawn");
            Set(animal, "def", New("Verse.ThingDef"));
            var hunt = New("Verse.Designation");
            var huntField = AccessTools.Field(hunt.GetType(), "def");
            var def = RuntimeHelpers.GetUninitializedObject(huntField.FieldType);
            huntField.SetValue(hunt, def);
            Set(def, "targetType", Enum.Parse(AccessTools.Field(def.GetType(), "targetType").FieldType, "Thing"));
            var residents = Array.CreateInstance(Client("FactionMapData"), 2);
            IDictionary OrdersFor(int index, object colony)
            {
                var data = RuntimeHelpers.GetUninitializedObject(residents.GetType().GetElementType());
                residents.SetValue(data, index);
                Set(data, "colony", colony);
                var designations = New("Verse.DesignationManager");
                Set(data, "designationManager", designations);
                return (IDictionary)Init(designations, "thingDesignations");
            }
            var bOrders = OrdersFor(0, b);
            var aOrders = OrdersFor(1, a);
            var orders = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(hunt.GetType()));
            orders.Add(hunt);
            var hunters = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(animal.GetType()));
            object Winner(object killer) => Call("ItemSources+Hunt", "Winner", animal, killer, hunters, residents, def);
            if (Winner(a) != null) throw new Exception("Unordered kill claimed");
            bOrders.Add(animal, orders);
            if (Winner(null) != b || Winner(a) != b) throw new Exception("Bleed-out or unrelated killer stole hunt");
            aOrders.Add(animal, orders);
            if (Winner(null) != a || Winner(b) != b) throw new Exception("Hunt ties depend on resident order");
            var hunter = New("Verse.Pawn");
            Set(hunter, "factionInt", b);
            var jobs = New("Verse.AI.Pawn_JobTracker");
            Set(hunter, "jobs", jobs);
            var hunting = New("Verse.AI.Job");
            Set(jobs, "curJob", hunting);
            var huntJob = New("Verse.JobDef");
            Set(huntJob, "driverClass", game.GetType("RimWorld.JobDriver_Hunt", true));
            Set(hunting, "def", huntJob);
            Set(hunting, "targetA", Activator.CreateInstance(game.GetType("Verse.LocalTargetInfo"), [animal]));
            hunters.Add(hunter);
            bOrders.Clear();
            if (Winner(null) != b || Winner(a) != a) throw new Exception("Hunter and killing blow priority reversed");
            aOrders.Clear();
            if (Winner(null) != b) throw new Exception("Hunt job without designation ignored");
            Set(huntJob, "driverClass", game.GetType("Verse.AI.JobDriver_AttackMelee", true));
            if (Winner(b) != null) throw new Exception("Ordinary attack treated as hunt");
            Console.WriteLine("COLONIES hunt designations, bleed-out, active hunter, killing blow and unrelated attack");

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
            var comp = Activator.CreateInstance(Client("MultiplayerMapComp"), [map]);
            ((IList)Init(state, "mapComps")).Add(comp);
            BuildingChecks.Check(game, mp, a, b);
            BuildingChecks.Forbidden(game, mp, state, manager, map, comp, a, b);
            BuildingChecks.Orders(game, mp, map, comp, a, b);
            PlacementChecks.Check(game, mp, map, a, b);
            Init(context, "maps");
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
