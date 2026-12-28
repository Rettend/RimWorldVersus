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
            object Colony()
            {
                var colony = New(faction);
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
        }
        finally
        {
            current.SetValue(null, oldGame);
            session.SetValue(null, oldSession);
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
        var owner = AccessTools.Method(mp.GetType("Multiplayer.Client.Factions.LooseItemWealth"), "Owner");
        Func<int> Lookup(int seller) => Expression.Lambda<Func<int>>(Expression.Call(owner,
            Expression.Default(game.GetType("Verse.IntVec3")), Expression.Constant(residents), Expression.Constant(seller))).Compile();
        var territory = Lookup(-1);
        if (territory() != 1 || Lookup(2)() != 2) throw new Exception("Overlapping homes");
        var zone = New(game.GetType("RimWorld.Zone_Stockpile"));
        Set(zone, "zoneManager", AccessTools.Field(data, "zoneManager").GetValue(residents.GetValue(2)));
        var group = New(slot);
        Set(group, "parent", zone);
        foreach (var grid in grids) grid.SetValue(group, 0, 0, 0);
        if (territory() != 3 || Lookup(2)() != 3) throw new Exception("Mirrored stockpile changed territory");
        NoAllocations("LooseItemWealth.Owner with three residents", territory);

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
            reconcile.Invoke(null, [Member(i), item, new HashSet<int>(former), residents]);
        }
        bool Allowed(int i) => (bool)AccessTools.Method(AccessTools.Field(permissions, "unforbidden").FieldType,
            "Contains").Invoke(AccessTools.Field(permissions, "unforbidden").GetValue(access[i]), [item]);
        AccessTools.Method(permissions, "SetAllowed").Invoke(access[0], [item, true, false]);
        Apply(0, [1, 2]);
        Apply(1, [0, 2]);
        Apply(2, [0, 1]);
        if (!Allowed(0) || !Allowed(1) || !Allowed(2)) throw new Exception("Group join lost access");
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
        object Merge(object a, object b) => AccessTools.Method(type, "Union").Invoke(a, [b]);
        object Change(object a, object b) => AccessTools.Method(type, "IncreasesSince").Invoke(a, [b]);
        var a = Amount(80, 1);
        var b = Amount(20, 2);
        var pooled = Amount(80, 2);
        if (!Merge(a, b).Equals(pooled) || !Merge(b, a).Equals(pooled) ||
            !Change(pooled, a).Equals(Amount(0, 2)) || !Change(pooled, b).Equals(Amount(80, 0)) ||
            !Change(pooled, pooled).Equals(Amount(0, 0)) || !Change(b, pooled).Equals(Amount(0, 0)))
            throw new Exception("Research merge or outgoing change included unrelated progress");
        Console.WriteLine("ALLIES progress and techprint maxima, change detection");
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
        bool Wins(int actor, int candidate, int current) => (bool)prefer.Invoke(null, [actor, candidate, current]);
        if (!Wins(3, 3, 1) || Wins(3, 1, 3) || !Wins(3, 1, 2) || Wins(3, 2, 1))
            throw new Exception("Overlapping stockpile tie breaker");
        Console.WriteLine("ALLIES overlapping stockpile preference: own, then lowest ID");
        Console.WriteLine("ALLIES item flags: borrower toggle, ownership, third-party and independent access");
    }
}
