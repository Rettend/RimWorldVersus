using System.Collections;
using System.Reflection;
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
            if (Connected(a).Count != 3 || !Connected(c).Contains(a)) throw new Exception("Disconnected research");
            if (!Allied(a, b) || !Allied(b, c) || Allied(a, c) || Allied(a, a))
                throw new Exception("Alliance followed an indirect relationship");
            var useLetter = AccessTools.Method(mp.GetType("Multiplayer.Client.ModCompat.Yart"), "UseLetter");
            if ((bool)useLetter.Invoke(null, [true]) || (bool)useLetter.Invoke(null, [false]))
                throw new Exception("YART replaced the researcher's dialog");
            Console.WriteLine("ALLIES A-B then B-C: connected research, direct relations, YART setting filter");
        }
        finally
        {
            current.SetValue(null, oldGame);
            session.SetValue(null, oldSession);
        }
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
            AccessTools.Method(type, "Separate").Invoke(data, [item, owner, former, other]);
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
        Console.WriteLine("ALLIES item flags: borrower toggle, ownership, third-party and independent access");
    }
}
