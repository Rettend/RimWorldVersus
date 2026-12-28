using System.Collections;
using System.Reflection;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class AllianceChecks
{
    internal static void Relations(Assembly game, Assembly mp)
    {
        var root = mp.GetType("Multiplayer.Client.Multiplayer", true);
        var session = AccessTools.Field(root, "session");
        var current = AccessTools.Field(root, "game");
        var oldSession = session.GetValue(null);
        var oldGame = current.GetValue(null);
        object New(Type type) => RuntimeHelpers.GetUninitializedObject(type);
        object Init(object obj, string name)
        {
            var field = AccessTools.Field(obj.GetType(), name);
            var value = New(field.FieldType);
            field.SetValue(obj, value);
            return value;
        }

        try
        {
            var state = New(session.FieldType);
            var client = AccessTools.Field(session.FieldType, "client");
            client.SetValue(state, New(client.FieldType.Assembly.GetType("Multiplayer.Common.LiteNetConnection", true)));
            session.SetValue(null, state);
            var world = New(current.FieldType);
            current.SetValue(null, world);
            var comp = Init(world, "gameComp");
            AccessTools.Field(comp.GetType(), "multifaction").SetValue(comp, true);
            var faction = game.GetType("RimWorld.Faction", true);
            var relations = AccessTools.Field(faction, "relations");
            int nextId = 1;
            object Colony()
            {
                var colony = New(faction);
                AccessTools.Field(faction, "loadID").SetValue(colony, nextId++);
                var def = Init(colony, "def");
                AccessTools.Field(def.GetType(), "isPlayer").SetValue(def, true);
                relations.SetValue(colony, Activator.CreateInstance(relations.FieldType));
                return colony;
            }
            void Link(object from, object to, string kind)
            {
                var relation = Activator.CreateInstance(game.GetType("RimWorld.FactionRelation"),
                    [to, Enum.Parse(game.GetType("RimWorld.FactionRelationKind"), kind)]);
                ((IList)relations.GetValue(from)).Add(relation);
            }
            var check = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.PlayerRelations"), "Allied");
            bool Allied(object from, object to) => (bool)check.Invoke(null, [from, to]);
            var a = Colony();
            var b = Colony();
            var c = Colony();
            Link(a, b, "Ally");
            Link(b, a, "Ally");
            Link(a, c, "Neutral");
            var players = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(faction));
            foreach (var player in new[] { a, b, c }) players.Add(player);
            IList Connected(object actor) => (IList)AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedResearch"),
                "Connected").Invoke(null, [actor, players]);
            if (Connected(a).Count != 2) throw new Exception("Research reached a neutral player");
            var access = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedJobs"), "CanUse");
            var fish = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedFishing"), "CountsCarrier");
            foreach (var method in new[] { access, fish })
                if (!(bool)method.Invoke(null, [a, a]) || !(bool)method.Invoke(null, [a, b]) || (bool)method.Invoke(null, [a, c]))
                    throw new Exception($"Unsafe {method.Name} permission");
            var table = New(game.GetType("RimWorld.Building_WorkTable"));
            var pawn = New(game.GetType("Verse.Pawn"));
            AccessTools.Field(pawn.GetType(), "factionInt").SetValue(pawn, a);
            var order = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedJobs+BillAccess"), "Prefix");
            bool Accept(object owner)
            {
                AccessTools.Field(table.GetType(), "factionInt").SetValue(table, owner);
                return (bool)order.Invoke(null, [pawn, table]);
            }
            if (!Accept(b) || Accept(c)) throw new Exception("Bill work giver ignored relations");
            Console.WriteLine("ALLIES bill access and fish carriers: own, allied, neutral");
            var enemy = Colony();
            Link(a, enemy, "Hostile");
            Ownership(game, mp, a, b, c, enemy);
            Link(b, c, "Ally");
            Link(c, b, "Ally");
            ((IList)relations.GetValue(a)).RemoveAt(1);
            Link(a, c, "Ally");
            Link(c, a, "Ally");
            if (Connected(a).Count != 3 || !Connected(c).Contains(a)) throw new Exception("Disconnected research");
            if (!Allied(a, b) || !Allied(b, c) || !Allied(a, c) || Allied(a, a))
                throw new Exception("Incorrect group membership");
            var allied = Expression.Lambda<Func<bool>>(Expression.Call(check,
                Expression.Constant(a), Expression.Constant(c))).Compile();
            NoAllocations("Allied", allied);
            var useLetter = AccessTools.Method(mp.GetType("Multiplayer.Client.ModCompat.Yart"), "UseLetter");
            if ((bool)useLetter.Invoke(null, [true]) || (bool)useLetter.Invoke(null, [false]))
                throw new Exception("YART replaced the researcher's dialog");
            Console.WriteLine("ALLIES two- and three-member research groups, YART setting filter");
            InterfaceReads(game, mp);
            ColonyChecks.Orders(game, mp, world, a, b);
        }
        finally
        {
            current.SetValue(null, oldGame);
            session.SetValue(null, oldSession);
        }
    }

    static void StoredItems(Assembly game, Assembly mp, object actor, object ally, object neutral,
        object def, MethodInfo get, MethodInfo record)
    {
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        FieldInfo Field(object obj, string name) => AccessTools.Field(obj.GetType(), name);
        var map = New("Verse.Map");
        var lister = New("Verse.ListerThings");
        Field(map, "listerThings").SetValue(map, lister);
        var groups = Field(lister, "listsByGroup");
        var lists = Array.CreateInstance(groups.FieldType.GetElementType(), 3);
        var buildings = (IList)Activator.CreateInstance(groups.FieldType.GetElementType());
        lists.SetValue(buildings, 2);
        groups.SetValue(lister, lists);
        object Store(string name)
        {
            var building = New("RimWorld.Building_" + name);
            buildings.Add(building);
            Field(building, "factionInt").SetValue(building, actor);
            var field = Field(building, "innerContainer");
            var type = field.FieldType.IsGenericType ? field.FieldType :
                game.GetType("Verse.ThingOwner`1").MakeGenericType(game.GetType("Verse.Thing"));
            var container = RuntimeHelpers.GetUninitializedObject(type);
            field.SetValue(building, container);
            var inner = Field(container, "innerList");
            var items = (IList)Activator.CreateInstance(inner.FieldType);
            inner.SetValue(container, items);
            var item = RuntimeHelpers.GetUninitializedObject(type.GetGenericArguments()[0]);
            Field(item, "def").SetValue(item, def);
            items.Add(item);
            return item;
        }
        var book = Store("Bookcase");
        var gear = Store("OutfitStand");
        var buried = Store("Grave");
        var assign = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedItems"), "AssignContents");
        record.Invoke(null, [gear, neutral]);
        assign.Invoke(null, [map, null, actor]);
        if (get.Invoke(null, [book]) != actor || get.Invoke(null, [gear]) != neutral || get.Invoke(null, [buried]) != null)
            throw new Exception("Hosted storage claimed unrelated contents");
        record.Invoke(null, [gear, null]);
        assign.Invoke(null, [map, null, null]);
        if (get.Invoke(null, [gear]) != actor) throw new Exception("Stored gear missed by migration");
        var changes = (IList)Activator.CreateInstance(assign.GetParameters()[1].ParameterType);
        var kind = game.GetType("RimWorld.FactionRelationKind");
        changes.Add(Activator.CreateInstance(changes.GetType().GetGenericArguments()[0],
            [Field(actor, "loadID").GetValue(actor), Field(ally, "loadID").GetValue(ally),
             Enum.Parse(kind, "Ally"), Enum.Parse(kind, "Neutral")]));
        foreach (var item in new[] { book, gear, buried }) record.Invoke(null, [item, ally]);
        assign.Invoke(null, [map, changes, null]);
        if (get.Invoke(null, [book]) != actor || get.Invoke(null, [gear]) != actor || get.Invoke(null, [buried]) != ally)
            throw new Exception("Stored ownership after separation");
        Console.WriteLine("ALLIES hosting, migration and separation: books, outfit stands and graves");
    }

    static void Ownership(Assembly game, Assembly mp, object actor, object ally, object neutral, object enemy)
    {
        var type = mp.GetType("Multiplayer.Client.Factions.ItemOwnership", true);
        var get = AccessTools.Method(type, "Get");
        var record = AccessTools.Method(type, "Record");
        var blocked = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.NeutralItems"), "Owner");
        var stack = AccessTools.Method(type.GetNestedType("Stack", BindingFlags.NonPublic), "Merges");
        var stock = AccessTools.Method(type, "Stock");
        var def = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.ThingDef"));
        var category = AccessTools.Field(def.GetType(), "category");
        category.SetValue(def, Enum.Parse(category.FieldType, "Item"));
        object Item()
        {
            var item = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Thing"));
            AccessTools.Field(item.GetType(), "def").SetValue(item, def);
            return item;
        }
        var first = Item();
        var second = Item();
        record.Invoke(null, [first, actor]);
        foreach (var owner in new[] { null, actor, ally, neutral, enemy })
        {
            record.Invoke(null, [second, owner]);
            bool shared = owner == actor || owner == ally;
            if ((bool)stack.Invoke(null, [actor, owner, actor]) != (shared || owner == null) ||
                (bool)stack.Invoke(null, [owner, actor, neutral]) != shared ||
                (bool)stack.Invoke(null, [null, owner, actor]) != (shared || owner == null) ||
                (bool)stock.Invoke(null, [second, actor]) != (owner == null || owner == actor || owner == ally) ||
                (blocked.Invoke(null, [second, actor]) != null) != (owner == neutral) ||
                get.Invoke(null, [second]) != owner) throw new Exception("Item ownership mismatch");
        }
        var harmony = new Harmony("tests.allies.markers");
        try
        {
            harmony.Patch(AccessTools.PropertyGetter(mp.GetType("Multiplayer.Client.Multiplayer"), "InInterface"),
                prefix: new HarmonyMethod(typeof(AllianceChecks), nameof(Interface)));
            var set = AccessTools.Method(type, "Set");
            reading = true;
            set.Invoke(null, [first, enemy]);
            if (get.Invoke(null, [first]) != actor) throw new Exception("Interface changed ownership");
            reading = false;
            var split = AccessTools.Method(type.GetNestedType("Split", BindingFlags.NonPublic), "Postfix");
            split.Invoke(null, [first, second]);
            if (get.Invoke(null, [second]) != actor) throw new Exception("Split did not copy owner");
            var pawn = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Pawn"));
            AccessTools.Field(pawn.GetType(), "factionInt").SetValue(pawn, actor);
            var hunt = AccessTools.Field(mp.GetType("Multiplayer.Client.Factions.ItemSources+Hunt"), "current");
            var death = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.ItemSources+Death"), "Postfix");
            var recipe = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.ItemSources+Recipe"), "Postfix");
            var prey = RuntimeHelpers.GetUninitializedObject(pawn.GetType());
            var corpse = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Corpse"));
            AccessTools.Field(corpse.GetType(), "def").SetValue(corpse, def);
            var prior = hunt.GetValue(null);
            try
            {
                hunt.SetValue(null, Activator.CreateInstance(hunt.FieldType, [prey, actor]));
                death.Invoke(null, [RuntimeHelpers.GetUninitializedObject(pawn.GetType()), corpse]);
                if (get.Invoke(null, [corpse]) != null) throw new Exception("Nested death inherited hunt");
                death.Invoke(null, [prey, corpse]);
                if (get.Invoke(null, [corpse]) != actor) throw new Exception("Hunt lost before hauling");
                var meat = Item();
                recipe.Invoke(null, [meat, pawn]);
                if (get.Invoke(null, [meat]) != actor) throw new Exception("Butchery lost worker ownership");
            }
            finally { hunt.SetValue(null, prior); }
            Console.WriteLine("ALLIES hunt corpse before pickup, nested death and butchery");
            var trade = AccessTools.Method(type.GetNestedType("Trade", BindingFlags.NonPublic), "Prefix");
            var action = trade.GetParameters()[1].ParameterType;
            trade.Invoke(null, [second, Enum.Parse(action, "PlayerSells"), pawn]);
            if (get.Invoke(null, [second]) != null) throw new Exception("Trader kept colony marker");
            trade.Invoke(null, [second, Enum.Parse(action, "PlayerBuys"), pawn]);
            if (get.Invoke(null, [second]) != actor) throw new Exception("Purchase lost its buyer");
            var holder = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Pawn_CarryTracker"));
            AccessTools.Field(holder.GetType(), "pawn").SetValue(holder, pawn);
            var container = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.ThingOwner`1")
                .MakeGenericType(game.GetType("Verse.Thing")));
            AccessTools.Field(container.GetType(), "owner").SetValue(container, holder);
            record.Invoke(null, [second, neutral]);
            var accepts = AccessTools.Method(type.GetNestedType("Accept", BindingFlags.NonPublic), "Prefix");
            if ((bool)accepts.Invoke(null, [container, second])) throw new Exception("Neutral pickup accepted");
            var pickup = AccessTools.Method(type.GetNestedType("Pickup", BindingFlags.NonPublic), "Postfix");
            foreach (var owner in new[] { null, enemy })
            {
                record.Invoke(null, [second, owner]);
                if (!(bool)accepts.Invoke(null, [container, second])) throw new Exception("Legal pickup rejected");
                pickup.Invoke(null, [container, second]);
                if (get.Invoke(null, [second]) != actor) throw new Exception("Hauling did not transfer ownership");
            }
            var count = AccessTools.Field(first.GetType(), "stackCount");
            harmony.Patch(AccessTools.Method(game.GetType("RimWorld.ReliquaryUtility"), "IsRelic"),
                prefix: new HarmonyMethod(typeof(AllianceChecks), nameof(SkipRelicCheck)));
            var absorb = type.GetNestedType("Absorb", BindingFlags.NonPublic);
            harmony.Patch(AccessTools.Method(first.GetType(), "TryAbsorbStack"),
                prefix: new HarmonyMethod(absorb, "Prefix"), postfix: new HarmonyMethod(absorb, "Postfix"));
            AccessTools.Field(def.GetType(), "stackLimit").SetValue(def, 10);
            foreach (var item in new[] { first, second })
                AccessTools.Field(item.GetType(), "mapIndexOrState").SetValue(item, (sbyte)-1);
            record.Invoke(null, [first, null]);
            count.SetValue(first, 10);
            count.SetValue(second, 5);
            void Absorb() => AccessTools.Method(first.GetType(), "TryAbsorbStack").Invoke(first, [second, true]);
            Absorb();
            if (get.Invoke(null, [first]) != null) throw new Exception("Full stack claimed");
            count.SetValue(first, 8);
            Absorb();
            if (get.Invoke(null, [first]) != actor || (int)count.GetValue(second) != 3)
                throw new Exception("Partial transfer lost ownership");
            var canStack = AccessTools.Method(first.GetType(), "CanStackWith");
            harmony.Patch(canStack, postfix: new HarmonyMethod(stack.DeclaringType, "Postfix"));
            AccessTools.Field(first.GetType(), "holdingOwner").SetValue(first, container);
            var hands = AccessTools.Method(type.GetNestedType("HaulStacks", BindingFlags.NonPublic), "FitsHands");
            foreach (var owner in new[] { null, actor, ally, neutral, enemy })
            {
                record.Invoke(null, [second, owner]);
                if ((bool)hands.Invoke(null, [second, first]) != (owner != neutral))
                    throw new Exception("Haul selection disagrees with pickup");
            }
            count.SetValue(first, 9);
            Absorb();
            if ((int)count.GetValue(second) != 2 || get.Invoke(null, [first]) != actor || get.Invoke(null, [second]) != enemy)
                throw new Exception("Hostile remainder changed hands");
            var current = AccessTools.Field(game.GetType("Verse.Current"), "gameInt");
            var previous = current.GetValue(null);
            try
            {
                var world = RuntimeHelpers.GetUninitializedObject(current.FieldType);
                var maps = AccessTools.Field(current.FieldType, "maps");
                var list = (IList)Activator.CreateInstance(maps.FieldType);
                var map = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Map"));
                list.Add(map);
                maps.SetValue(world, list);
                current.SetValue(null, world);
                AccessTools.Field(first.GetType(), "holdingOwner").SetValue(first, null);
                AccessTools.Field(first.GetType(), "mapIndexOrState").SetValue(first, (sbyte)0);
                foreach (var owner in new[] { actor, ally, enemy, neutral })
                {
                    record.Invoke(null, [second, owner]);
                    if ((bool)canStack.Invoke(first, [second]) != (owner == actor))
                        throw new Exception("Nearby placement merged colonies");
                }
                var loading = mp.GetType("Multiplayer.Client.Factions.AlliedLoading");
                var refresh = loading.GetNestedType("Refresh", BindingFlags.NonPublic);
                var begin = AccessTools.Method(refresh, "Prefix");
                var end = AccessTools.Method(refresh, "Finalizer");
                var active = AccessTools.Field(refresh, "current");
                var previousScope = new object[1];
                begin.Invoke(null, previousScope);
                try
                {
                    var scope = active.GetValue(null);
                    AccessTools.Field(scope.GetType(), "map").SetValue(scope, map);
                    AccessTools.Field(scope.GetType(), "actor").SetValue(scope, actor);
                    var field = AccessTools.Field(scope.GetType(), "committed");
                    var committed = Activator.CreateInstance(field.FieldType);
                    AccessTools.Method(field.FieldType, "Add").Invoke(committed, [first]);
                    field.SetValue(scope, committed);
                    var nested = new object[1];
                    begin.Invoke(null, nested);
                    if (active.GetValue(null) == scope) throw new Exception("Refresh reused stale commitments");
                    end.Invoke(null, nested);
                    if (!(bool)AccessTools.Method(loading, "Committed").Invoke(null, [first, actor]))
                        throw new Exception("Nested refresh lost commitments");
                }
                finally { end.Invoke(null, previousScope); }
                Console.WriteLine("ALLIES nearby placement and nested loading refresh");
            }
            finally { current.SetValue(null, previous); }
            var dispenser = RuntimeHelpers.GetUninitializedObject(game.GetType("RimWorld.Building_NutrientPasteDispenser"));
            AccessTools.Field(dispenser.GetType(), "factionInt").SetValue(dispenser, actor);
            var ingestible = AccessTools.Field(def.GetType(), "ingestible");
            var food = RuntimeHelpers.GetUninitializedObject(ingestible.FieldType);
            ingestible.SetValue(def, food);
            AccessTools.Field(food.GetType(), "cachedNutrition").SetValue(food, 1f);
            var preference = AccessTools.Field(food.GetType(), "preferability");
            preference.SetValue(food, Enum.Parse(preference.FieldType, "RawBad"));
            var feed = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.ItemSources+Feedstock"), "Accepts");
            foreach (var owner in new[] { null, actor, ally, neutral, enemy })
            {
                record.Invoke(null, [second, owner]);
                if ((bool)feed.Invoke(null, [second, dispenser]) != (owner != neutral))
                    throw new Exception("Dispenser ignored ingredient ownership");
            }
            var made = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.ItemSources+Production"), "Made");
            var permit = RuntimeHelpers.GetUninitializedObject(game.GetType("RimWorld.RoyalTitlePermitWorker_DropResources"));
            AccessTools.Field(permit.GetType(), "caller").SetValue(permit, pawn);
            foreach (var source in new[] { dispenser, permit, pawn })
            {
                var product = Item();
                made.Invoke(null, [product, source]);
                if (get.Invoke(null, [product]) != actor) throw new Exception("Product lost its producer");
            }
            Console.WriteLine("ALLIES hopper access, dispenser production and permit caller");
            StoredItems(game, mp, actor, ally, neutral, def, get, record);
            Console.WriteLine("ALLIES read-only interface, split inheritance, sale, purchase, pickup and partial absorption");
        }
        finally
        {
            reading = false;
            harmony.UnpatchAll(harmony.Id);
        }
        record.Invoke(null, [second, neutral]);
        var read = Expression.Lambda<Func<bool>>(Expression.NotEqual(Expression.Call(blocked,
            Expression.Constant(second), Expression.Constant(actor)), Expression.Constant(null, actor.GetType()))).Compile();
        NoAllocations("Neutral item access", read);
        var job = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.AI.Job"));
        var queue = AccessTools.Field(job.GetType(), "targetQueueA");
        var targets = (IList)Activator.CreateInstance(queue.FieldType);
        targets.Add(Activator.CreateInstance(game.GetType("Verse.LocalTargetInfo"), [second]));
        queue.SetValue(job, targets);
        var invalid = AccessTools.Method(blocked.DeclaringType, "Blocked");
        if (!(bool)invalid.Invoke(null, [job, actor, true])) throw new Exception("Queued ingredient bypassed ownership");
        record.Invoke(null, [second, null]);
        if ((bool)invalid.Invoke(null, [job, actor, true])) throw new Exception("Released item remained protected");
        Console.WriteLine("ALLIES unowned, own, allied, neutral and hostile stock, stack merging and queued ingredients");
    }

    static bool reading;
    static bool SkipRelicCheck() => false;

    static bool Interface(ref bool __result)
    {
        __result = reading;
        return false;
    }

    static void InterfaceReads(Assembly game, Assembly mp)
    {
        var harmony = new Harmony("tests.allies.reads");
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        Type Patch(string name) => mp.GetType("Multiplayer.Client.Factions." + name, true);
        try
        {
            harmony.Patch(AccessTools.PropertyGetter(mp.GetType("Multiplayer.Client.Multiplayer"), "InInterface"),
                prefix: new HarmonyMethod(typeof(AllianceChecks), nameof(Interface)));
            foreach (var name in new[] { "AlliedBills+Worker", "AlliedBills+Binding", "AlliedFishing+Pause", "AlliedFishing+Recheck" })
                harmony.CreateClassProcessor(Patch(name)).Patch();
            reading = true;
            var zone = New("RimWorld.Zone_Fishing");
            var paused = AccessTools.Field(zone.GetType(), "pausedDueToResourceCount");
            paused.SetValue(zone, true);
            AccessTools.Method(zone.GetType(), "RecheckPausedDueToResourceCount").Invoke(zone, null);
            if (!(bool)AccessTools.PropertyGetter(zone.GetType(), "PausedDueToResourceCount").Invoke(zone, null) ||
                !(bool)paused.GetValue(zone)) throw new Exception("Fishing UI changed the pause state");
            var bill = New("RimWorld.Bill_ProductionWithUft");
            var item = New("Verse.UnfinishedThing");
            var work = AccessTools.Field(bill.GetType(), "boundUftInt");
            var binding = AccessTools.Field(item.GetType(), "boundBillInt");
            work.SetValue(bill, item);
            binding.SetValue(item, bill);
            AccessTools.Field(bill.GetType(), "deleted").SetValue(bill, true);
            void Read()
            {
                if (AccessTools.PropertyGetter(bill.GetType(), "BoundWorker").Invoke(bill, null) != null ||
                    AccessTools.PropertyGetter(item.GetType(), "BoundBill").Invoke(item, null) != null)
                    throw new Exception("Invalid binding returned from a getter");
            }
            Read();
            if (work.GetValue(bill) != item || binding.GetValue(item) != bill) throw new Exception("UI released binding");
            reading = false;
            Read();
            if (work.GetValue(bill) != null || binding.GetValue(item) != null) throw new Exception("Simulation kept invalid binding");
            Console.WriteLine("ALLIES fishing pause and unfinished work: interface reads and simulation cleanup");
        }
        finally
        {
            reading = false;
            harmony.UnpatchAll(harmony.Id);
        }
    }

    static void NoAllocations<T>(string name, Func<T> lookup)
    {
        for (int i = 0; i < 2048; ++i) lookup();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; ++i) lookup();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        if (bytes != 0) throw new Exception($"{name}: allocated {bytes} bytes in 4096 calls");
        Console.WriteLine($"ALLIES {name}: 0 bytes in 4096 calls");
    }

    static void Territory(Assembly game, Assembly mp)
    {
        object New(Type type) => RuntimeHelpers.GetUninitializedObject(type);
        object Set(object obj, string name, object value = null)
        {
            var field = AccessTools.Field(obj.GetType(), name);
            value ??= New(field.FieldType);
            field.SetValue(obj, value);
            return value;
        }

        var map = New(game.GetType("Verse.Map"));
        Set(map, "cellIndices", Activator.CreateInstance(game.GetType("Verse.CellIndices"), [1, 1]));
        var data = mp.GetType("Multiplayer.Client.FactionMapData");
        var residents = Array.CreateInstance(data, 3);
        var slot = game.GetType("RimWorld.SlotGroup");
        var grids = new Array[3];
        for (int i = 0; i < residents.Length; i++)
        {
            var member = New(data);
            residents.SetValue(member, i);
            Set(member, "factionId", i + 1);
            var areas = Set(member, "areaManager", Activator.CreateInstance(game.GetType("Verse.AreaManager"), [map]));
            var home = New(game.GetType("RimWorld.Area_Home"));
            Set(home, "areaManager", areas);
            var grid = Set(home, "innerGrid", Activator.CreateInstance(game.GetType("Verse.BoolGrid"), [1, 1]));
            Set(grid, "arr", new[] { i != 2 });
            ((IList)AccessTools.Field(areas.GetType(), "areas").GetValue(areas)).Add(home);
            grids[i] = Array.CreateInstance(slot, 1, 1, 1);
            Set(Set(member, "haulDestinationManager"), "groupGrid", grids[i]);
            Set(member, "zoneManager");
        }
        var owner = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.LooseItemWealth"), "Storage");
        Func<int> Lookup(int seller) => Expression.Lambda<Func<int>>(Expression.Call(owner,
            Expression.Default(game.GetType("Verse.IntVec3")), Expression.Constant(residents), Expression.Constant(seller))).Compile();
        var territory = Lookup(-1);
        if (territory() != -1 || Lookup(2)() != -1) throw new Exception("Overlapping homes");
        var zone = New(game.GetType("RimWorld.Zone_Stockpile"));
        Set(zone, "zoneManager", AccessTools.Field(data, "zoneManager").GetValue(residents.GetValue(2)));
        var group = New(slot);
        Set(group, "parent", zone);
        foreach (var grid in grids) grid.SetValue(group, 0, 0, 0);
        if (territory() != 3 || Lookup(2)() != 3) throw new Exception("Mirrored stockpile changed territory");
        NoAllocations("LooseItemWealth.Storage with three residents", territory);

        var permissions = mp.GetType("Multiplayer.Client.CustomFactionMapData");
        var item = New(game.GetType("Verse.Corpse"));
        Set(item, "def");
        Set(item, "thingIDNumber", 27);
        Set(item, "positionInt", Activator.CreateInstance(game.GetType("Verse.IntVec3")));
        var reconcile = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedItems"), "Reconcile");
        object Member(int i) => residents.GetValue(i);
        var access = new object[3];
        for (int i = 0; i < 3; i++)
        {
            access[i] = Set(Member(i), "permissions", Activator.CreateInstance(permissions, new object[] { null }));
            Set(access[i], "factionId", i + 1);
        }
        void Apply(int i, int[] allies, params int[] former)
        {
            var group = Array.CreateInstance(data, allies.Length);
            for (int j = 0; j < allies.Length; j++) group.SetValue(Member(allies[j]), j);
            Set(Member(i), "allies", group);
            reconcile.Invoke(null, [Member(i), item, new HashSet<int>(former)]);
        }
        bool Allowed(int i) => (bool)AccessTools.Method(AccessTools.Field(permissions, "unforbidden").FieldType,
            "Contains").Invoke(AccessTools.Field(permissions, "unforbidden").GetValue(access[i]), [item]);
        AccessTools.Method(permissions, "SetAllowed").Invoke(access[0], [item, true, false]);
        Apply(0, [1, 2]);
        Apply(1, [0, 2]);
        Apply(2, [0, 1]);
        if (!Allowed(0) || !Allowed(1) || !Allowed(2)) throw new Exception("Group join lost access");
        var storageOwner = New(game.GetType("RimWorld.Faction"));
        Set(storageOwner, "loadID", 3);
        AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.ItemOwnership"), "Record").Invoke(null, [item, storageOwner]);
        Apply(0, [1], 3);
        Apply(1, [0], 3);
        Apply(2, [], 1, 2);
        if (Allowed(0) || Allowed(1) || !Allowed(2)) throw new Exception("Group split lost stockpile ownership");
        Console.WriteLine("ALLIES three-member join and split with mirrored storage");
    }

    internal static void Research(Assembly mp)
    {
        var type = mp.GetType("Multiplayer.Client.Factions.AlliedResearch+Amount", true);
        object Amount(float progress, int prints) => Activator.CreateInstance(type, [progress, prints]);
        object Change(object after, object before) => AccessTools.Method(type, "IncreasesSince").Invoke(after, [before]);
        var research = type.DeclaringType;
        var join = AccessTools.Method(research, "Join");
        var credit = AccessTools.Method(research, "Credit");
        var manager = credit.GetParameters()[0].ParameterType;
        var def = credit.GetParameters()[1].ParameterType;
        object Project()
        {
            var project = RuntimeHelpers.GetUninitializedObject(def);
            AccessTools.Field(def, "baseCost").SetValue(project, 100f);
            return project;
        }

        var project = Project();
        var constructor = manager.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Single(ctor => ctor.GetParameters().Length == 3);
        var values = new Dictionary<object, IDictionary>();
        var techprints = new Dictionary<object, IDictionary>();
        IDictionary Values(object member) => values[member];
        object Colony(float progress, int prints)
        {
            var fields = constructor.GetParameters().Select(p => Activator.CreateInstance(p.ParameterType)).ToArray();
            var member = constructor.Invoke(fields);
            values[member] = (IDictionary)fields[0];
            techprints[member] = (IDictionary)fields[2];
            values[member][project] = progress;
            techprints[member][project] = prints;
            return member;
        }
        void Join(params object[] members)
        {
            var group = Array.CreateInstance(manager, members.Length);
            Array.Copy(members, group, members.Length);
            join.Invoke(null, [group, project]);
        }
        void Expect(object member, float progress, int prints)
        {
            if ((float)Values(member)[project] != progress || (int)techprints[member][project] != prints)
                throw new Exception($"Expected {progress} research and {prints} techprints");
        }
        bool Finish(object member, object work, bool completed = false) =>
            (bool)credit.Invoke(null, [member, project, work, completed]);

        var a = Colony(60, 1);
        var b = Colony(0, 2);
        var c = Colony(0, 0);
        Join(a, b);
        Expect(a, 60, 2);
        Expect(b, 30, 2);
        Join(c, b, a);
        Join(a, b, c);
        Expect(a, 60, 2);
        Expect(b, 30, 2);
        Expect(c, 30, 2);
        Values(a)[project] = 100f;
        Join(b, c, a);
        Expect(a, 100, 2);
        Expect(b, 50, 2);
        Expect(c, 50, 2);
        Console.WriteLine("ALLIES two- and three-member research floors, rejoin, techprint maximum");

        Values(b)[project] = 80f;
        var delta = Change(Amount(35, 3), Amount(30, 2));
        if (Finish(b, delta) || Finish(c, delta) || Finish(a, Amount(5, 0)))
            throw new Exception("Unexpected completion from shared work");
        Expect(b, 85, 3);
        Expect(c, 55, 3);
        Expect(a, 100, 2);
        if (!Finish(b, Amount(15, 0)) || !Finish(c, Amount(100, 3), true))
            throw new Exception("Ready ally missed completion");

        object Require(string name)
        {
            var field = AccessTools.Field(def, name);
            var list = (IList)Activator.CreateInstance(field.FieldType);
            field.SetValue(project, list);
            var dependency = Project();
            list.Add(dependency);
            return dependency;
        }
        var normal = Require("prerequisites");
        var hidden = Require("hiddenPrerequisites");
        Values(b)[hidden] = 100f;
        Values(c)[normal] = 100f;
        if (Finish(b, Amount(15, 0)) || Finish(c, Amount(100, 3), true) ||
            Values(b).Contains(normal) || Values(c).Contains(hidden))
            throw new Exception("Granted a missing prerequisite");
        Expect(b, MathF.BitDecrement(100f), 3);
        Expect(c, MathF.BitDecrement(100f), 3);
        Values(b)[normal] = Values(c)[hidden] = 100f;
        if (Finish(b, Amount(0, 4)) || !Finish(b, Amount(1, 0)) || !Finish(c, Amount(1, 0)))
            throw new Exception("Blocked projects must wait for more work");
        Console.WriteLine("ALLIES research deltas, completion eligibility, ordinary and hidden prerequisites");
    }

    internal static void Items(Assembly game, Assembly mp)
    {
        Territory(game, mp);
        var type = mp.GetType("Multiplayer.Client.CustomFactionMapData", true);
        var item = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Corpse"));
        AccessTools.Field(item.GetType(), "def").SetValue(item, RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.ThingDef")));
        AccessTools.Field(item.GetType(), "thingIDNumber").SetValue(item, 17);
        var a = Activator.CreateInstance(type, new object[] { null });
        var b = Activator.CreateInstance(type, new object[] { null });
        bool Set(object data, bool allowed, bool borrowed = false) =>
            (bool)AccessTools.Method(type, "SetAllowed").Invoke(data, [item, allowed, borrowed]);
        bool Shares(object data) => (bool)AccessTools.Method(type, "CanShare").Invoke(data, [item]);

        if (!Set(a, true) || !Shares(a) || !Set(b, true, true) || Shares(b) ||
            Set(a, true, true) || !Shares(a) || !Set(b, false, true) || !Shares(a) ||
            !Set(b, true) || !Shares(b) || !Set(b, false) || Shares(b))
            throw new Exception("Wrong direct-alliance item access");
        AccessTools.Field(type, "factionId").SetValue(a, 1);
        AccessTools.Field(type, "factionId").SetValue(b, 2);
        void Borrow(object data) => AccessTools.Method(type, "Toggle").Invoke(data, [item, true, true]);
        void Split(object data, int owner, int former, bool other = false) =>
            AccessTools.Method(type, "Separate").Invoke(data, [item, owner, owner == former, other]);
        Borrow(a);
        Borrow(b);
        if (Shares(a) || Shares(b)) throw new Exception("Borrower gained independent access");
        Split(a, 1, 2);
        Split(b, 1, 1);
        if (!Shares(a) || !Set(b, true)) throw new Exception("Breakup lost owner or kept borrower");
        Borrow(b);
        Split(b, -1, 1, true);
        if (Set(b, true, true) || Shares(b)) throw new Exception("Lost other ally's permission");
        Split(b, 3, 1);
        Split(a, -1, 2);
        if (!Set(b, true) || !Shares(a)) throw new Exception("Breakup outside owned territory");
        var prefer = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.AlliedStorage"), "Prefer");
        int Winner(params int[] order) => order.Aggregate((current, candidate) =>
            (bool)prefer.Invoke(null, [candidate, current]) ? candidate : current);
        if (Winner(3, 1, 2) != 1 || Winner(2, 3, 1) != 1 || Winner(1, 2, 3) != 1)
            throw new Exception("Overlapping stockpile tie breaker");
        Console.WriteLine("ALLIES overlapping stockpile preference: lowest ID in each registration order");
        Console.WriteLine("ALLIES item flags: borrower toggle, ownership, third-party and independent access");
    }
}
