using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using HarmonyLib;

internal static partial class DialogSessions
{
    static string translated, message;

    static bool Translate(string __0)
    {
        translated = __0;
        return false;
    }

    static bool Message(bool historical)
    {
        Require(!historical, "local portal warning must not allocate an archive ID");
        message = translated;
        return false;
    }

    static void CheckBusyPortal(Assembly game, Assembly mp, object portal, object session, object rival, Harmony harmony)
    {
        var translate = AccessTools.Method(game.GetType("Verse.Translator"), "Translate", [typeof(string)]);
        var notify = AccessTools.Method(game.GetType("Verse.Messages"), "Message",
            [typeof(string), game.GetType("Verse.MessageTypeDef"), typeof(bool)]);
        var state = AccessTools.Field(mp.GetType("Multiplayer.Client.Multiplayer"), "game").GetValue(null);
        var comp = ((IList)Get(state, "mapComps"))[0];
        var previous = Get(comp, "sessionManager");
        var previousFaction = Get(state, "myFaction");
        var manager = Activator.CreateInstance(previous.GetType(), [Get(comp, "map")]);
        var sessions = (IList)Get(manager, "allSessions");
        sessions.Add(session);
        harmony.Patch(translate, prefix: new HarmonyMethod(typeof(DialogSessions), nameof(Translate)));
        harmony.Patch(notify, prefix: new HarmonyMethod(typeof(DialogSessions), nameof(Message)));
        Set(comp, "sessionManager", manager);
        Set(state, "myFaction", rival);
        try
        {
            AccessTools.Method(session.GetType(), "OpenOrCreateSession").Invoke(null, [portal]);
            Require(message == "MpVersusPortalBusy" && sessions.Count == 1 && sessions[0] == session,
                "busy portal reports conflict and preserves its session");
        }
        finally
        {
            Set(comp, "sessionManager", previous);
            Set(state, "myFaction", previousFaction);
            harmony.Unpatch(translate, HarmonyPatchType.Prefix, harmony.Id);
            harmony.Unpatch(notify, HarmonyPatchType.Prefix, harmony.Id);
        }
    }

    static bool ExposeSessions(object __instance)
    {
        var manager = Get(__instance, "sessionManager");
        AccessTools.Method(manager.GetType(), "ExposeSessions").Invoke(manager, null);
        return false;
    }

    static void CheckRituals(Assembly game, Assembly mp, object map, object own)
    {
        Type G(string name) => game.GetType(name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client.Persistent." + name, true);
        object Init(string name, params object[] args) => Activator.CreateInstance(M(name), args);
        object Invoke(object obj, string name, params object[] args) =>
            AccessTools.Method(obj.GetType(), name).Invoke(obj, args);
        var manager = Init("SessionManager", map);
        var data = Init("RitualData");
        Set(data, "ritualLabel", "Test ritual");
        Set(data, "assignments", Init("MpRitualAssignments"));
        var ritual = Init("RitualSession", map, data, own);
        var psychic = Init("PsychicRitualSession", map);
        Set(psychic, "owner", own);
        var assignments = Init("MpPsychicRitualAssignments");
        Set(assignments, "session", psychic);
        Set(psychic, "assignments", assignments);
        var pawns = typeof(List<>).MakeGenericType(G("Verse.Pawn"));
        Set(psychic, "candidatePool", Activator.CreateInstance(G("Verse.AI.Group.PsychicRitualCandidatePool"),
            [Activator.CreateInstance(pawns), Activator.CreateInstance(pawns)]));
        Require((bool)Invoke(manager, "AddSession", ritual) && (bool)Invoke(manager, "AddSession", psychic), "open rituals");
        var common = mp.GetType("Multiplayer.Client.Multiplayer").GetField("serialization").FieldType.Assembly;
        var writer = Activator.CreateInstance(common.GetType("Multiplayer.Common.ByteWriter"), [0]);
        Invoke(manager, "WriteSessionData", writer);
        var reader = Activator.CreateInstance(common.GetType("Multiplayer.Common.ByteReader"), [Invoke(writer, "ToArray")]);
        var restored = Init("SessionManager", map);
        Invoke(restored, "ReadSessionData", reader);
        var saved = ((IList)Get(restored, "allSessions")).Cast<object>().ToDictionary(s => (int)Invoke(s, "get_SessionId"));
        foreach (var original in new[] { ritual, psychic })
        {
            Require(saved.TryGetValue((int)Invoke(original, "get_SessionId"), out var session) &&
                session.GetType() == original.GetType() && Get(session, "owner") == own && Get(session, "map") == map,
                "load " + original.GetType().Name);
            var contents = original == ritual ? Get(session, "data") : session;
            Require(Get(Get(contents, "assignments"), "session") == session, "ritual assignment owner");
            Require(original == ritual ? (string)Get(contents, "ritualLabel") == "Test ritual" :
                Get(session, "candidatePool") != null, "ritual contents");
        }
        Require((int)Invoke(reader, "get_Left") == 0 && mp.GetTypes().Count(t => !t.IsAbstract &&
            ritual.GetType().BaseType.IsAssignableFrom(t)) == saved.Count, "untested semi-persistent session");
        Console.WriteLine("DIALOG both ritual sessions restored from join data after spawn");
    }

    static void CheckLog(string __0)
    {
        if (__0.Contains("from a different thread") && (__0.StartsWith("Tried to get a resource") ||
            __0.StartsWith("Tried to get a material") || __0.StartsWith("Tried to create a texture"))) return;
        throw new Exception("Native error during session checks: " + __0);
    }

    static void CheckSavedSessions(Assembly game, Assembly mp, object map, object caravan, object own, object rival, Harmony harmony)
    {
        Type G(string name) => game.GetType(name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(G(name));
        object Init(string name, params object[] args) => Activator.CreateInstance(M(name), args);
        object Invoke(object obj, string name, params object[] args) =>
            AccessTools.Method(obj.GetType(), name).Invoke(obj, args);
        object Static(Type type, string name) => AccessTools.Field(type, name).GetValue(null);
        IList ListOf(string type) => (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(G(type)));
        var current = Static(G("Verse.Current"), "gameInt");
        var factions = Get(Get(current, "worldInt"), "factionManager");
        Set(Get(current, "worldInt"), "ideoManager", Activator.CreateInstance(G("RimWorld.IdeoManager")));
        var all = ListOf("RimWorld.Faction");
        all.Add(own);
        Set(factions, "allFactions", all);
        Set(own, "loadID", 17);
        var world = Get(Static(M("Multiplayer"), "game"), "worldComp");
        var trading = (IList)Activator.CreateInstance(AccessTools.Field(world.GetType(), "trading").FieldType);
        Set(world, "trading", trading);
        object Thing(string type, int id)
        {
            var thing = New(type);
            var def = New("Verse.ThingDef");
            Set(def, "defName", "Fixture" + id);
            Set(thing, "def", def);
            Set(thing, "thingIDNumber", id);
            Set(thing, "mapIndexOrState", (sbyte)0);
            Set(thing, "factionInt", own);
            return thing;
        }

        var portal = Thing("RimWorld.MapPortal", 101);
        var pod = Thing("Verse.ThingWithComps", 102);
        var transporter = New("RimWorld.CompTransporter");
        Set(transporter, "parent", pod);
        var comps = ListOf("Verse.ThingComp");
        comps.Add(transporter);
        Set(pod, "comps", comps);
        var negotiator = Thing("Verse.Pawn", 103);
        var health = New("Verse.Pawn_HealthTracker");
        Set(health, "healthState", Enum.Parse(G("Verse.PawnHealthState"), "Mobile"));
        Set(negotiator, "health", health);
        var trader = Thing("Verse.Pawn", 104);
        var letter = New("RimWorld.ChoiceLetter_GrowthMoment");
        Set(letter, "pawn", negotiator);
        var things = new[] { portal, pod, negotiator, trader };
        var scribe = G("Verse.Scribe");
        var mode = AccessTools.Field(scribe, "mode");
        harmony.Patch(AccessTools.Method(G("Verse.Log"), "Error", [typeof(string)]), prefix: new HarmonyMethod(typeof(DialogSessions), nameof(CheckLog)));
        harmony.CreateClassProcessor(M("CancelTradeDealReset")).Patch();
        var expose = AccessTools.Method(M("MultiplayerMapComp"), "ExposeData");
        // Exercise the real session manager without loading unrelated map ledgers.
        harmony.Patch(expose, prefix: new HarmonyMethod(typeof(DialogSessions), nameof(ExposeSessions)));
        var checkedTypes = new HashSet<Type>();
        try
        {
            foreach (var location in new[] { map, null })
            {
                var container = Init("MultiplayerMapComp", location);
                var manager = Get(container, "sessionManager");
                var expected = new Dictionary<int, object>();
                void Add(object session)
                {
                    Require((bool)Invoke(manager, "AddSession", session), "open " + session.GetType());
                    expected.Add((int)Invoke(session, "get_SessionId"), session);
                }
                var growth = Init("Persistent.GrowthMomentSession", location);
                Set(growth, "letter", letter);
                Set(growth, "passionIndexes", new List<int> { 2 });
                Add(growth);
                if (location != null)
                {
                    var forming = Init("CaravanFormingSession", own, map);
                    Set(forming, "autoSelectTravelSupplies", true);
                    Set(forming, "transferables", ListOf("RimWorld.TransferableOneWay"));
                    Add(forming);
                    var loading = Init("TransporterLoading", own, map);
                    var pods = ListOf("Verse.ThingWithComps");
                    pods.Add(pod);
                    Set(loading, "pods", pods);
                    Set(loading, "transferables", ListOf("RimWorld.TransferableOneWay"));
                    Add(loading);
                    var entering = Init("Persistent.MapPortalSession", map);
                    Set(entering, "portal", portal);
                    Set(entering, "owner", own);
                    Set(entering, "transferables", ListOf("RimWorld.TransferableOneWay"));
                    Add(entering);
                }
                else
                {
                    var split = Init("Persistent.CaravanSplittingSession", location);
                    Set(split, "caravan", caravan);
                    Set(split, "owner", own);
                    Set(split, "transferables", ListOf("RimWorld.TransferableOneWay"));
                    Add(split);
                    var trade = Init("MpTradeSession", location);
                    Set(trade, "trader", trader);
                    Set(trade, "playerNegotiator", negotiator);
                    Set(trade, "owner", own);
                    var cancel = AccessTools.Field(M("CancelTradeDealReset"), "cancel");
                    cancel.SetValue(null, true);
                    try { Set(trade, "deal", Init("MpTradeDeal", trade)); }
                    finally { cancel.SetValue(null, false); }
                    Add(trade);
                }

                var xml = new XmlDocument();
                xml.LoadXml((string)Invoke(Static(scribe, "saver"), "DebugOutputFor", container));
                trading.Clear();
                foreach (var thing in things) Set(thing, "mapIndexOrState", (sbyte)-1);
                var loader = Static(scribe, "loader");
                mode.SetValue(null, Enum.Parse(mode.FieldType, "LoadingVars"));
                var read = AccessTools.Method(G("Verse.ScribeExtractor"), "SaveableFromNode").MakeGenericMethod(container.GetType());
                var loaded = read.Invoke(null, [xml.DocumentElement, new object[] { location }]);
                var directory = Get(Get(loader, "crossRefs"), "loadedObjectDirectory");
                foreach (var reference in things.Concat([own, caravan, letter])) Invoke(directory, "RegisterLoaded", reference);
                Invoke(loader, "FinalizeLoading");
                var restored = Get(loaded, "sessionManager");
                var open = ((IList)Get(restored, "allSessions")).Cast<object>().ToDictionary(s => (int)Invoke(s, "get_SessionId"));
                foreach (var (id, original) in expected)
                {
                    var type = original.GetType();
                    Require(open.TryGetValue(id, out var saved) && saved.GetType() == type && saved != original,
                        "missing before spawn: " + type.Name);
                    checkedTypes.Add(type);
                    bool valid = type.Name switch
                    {
                        "MapPortalSession" => Get(saved, "portal") == portal && Get(saved, "owner") == own &&
                            !(bool)Invoke(portal, "get_Spawned"),
                        "TransporterLoading" => Get(saved, "faction") == own && ((IList)Get(saved, "transporters"))[0] == transporter,
                        "CaravanFormingSession" => Get(saved, "faction") == own && (bool)Get(saved, "autoSelectTravelSupplies"),
                        "CaravanSplittingSession" => Get(saved, "caravan") == caravan && Get(saved, "owner") == own,
                        "MpTradeSession" => Get(saved, "trader") == trader && Get(saved, "playerNegotiator") == negotiator &&
                            Get(saved, "owner") == own && Get(Get(saved, "deal"), "session") == saved && trading.Contains(saved),
                        "GrowthMomentSession" => Get(saved, "letter") == letter && ((List<int>)Get(saved, "passionIndexes")).Single() == 2,
                        _ => false
                    };
                    Require(valid, "restored data: " + type.Name);
                    if (type.Name == "MapPortalSession")
                    {
                        Invoke(saved, "TryAccept", Array.Empty<int>());
                        Set(saved, "owner", null);
                        Require(!(bool)Invoke(saved, "get_IsSessionValid"), "reject ownerless portal");
                        Set(saved, "owner", own);
                    }
                }
                var ticking = (IList)Get(restored, "tickingSessions");
                Require(ticking.Count == (location == null ? 3 : 4) && open.Values.All(ticking.Contains), "ticking sessions");
                foreach (var thing in things) Set(thing, "mapIndexOrState", (sbyte)0);
                if (location != null)
                    CheckBusyPortal(game, mp, portal, open.Values.Single(s => s.GetType().Name == "MapPortalSession"), rival, harmony);
                foreach (var session in open.Values)
                    Require((bool)Invoke(session, "get_IsSessionValid"), "after spawn: " + session.GetType().Name);
            }
        }
        finally { harmony.Unpatch(expose, HarmonyPatchType.Prefix, harmony.Id); }
        var exposable = M("Persistent.MapPortalSession").BaseType;
        Require(checkedTypes.SetEquals(mp.GetTypes().Where(t => !t.IsAbstract && exposable.IsAssignableFrom(t))), "untested saved session");
        Console.WriteLine($"DIALOG {checkedTypes.Count} saved session types restored before spawn");
    }
}
