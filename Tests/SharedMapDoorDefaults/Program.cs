using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Xml;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;

var managed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "game-managed-dir.txt")).Trim();
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(managed, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
// Load game types only after the read-only assembly resolver is installed.
Assembly.GetExecutingAssembly().GetType(nameof(DoorDefaultsChecks))!.GetMethod(nameof(DoorDefaultsChecks.Run))!
    .Invoke(null, new object[] { args });

static class DoorDefaultsChecks
{
    internal static Faction? GetById(this FactionManager manager, int id) =>
        manager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == id);

    public static void Run(string[] saves)
    {
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            checks++;
        }

        var host = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        var opponent = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        var npc = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        var natural = Thing<Building_Door>(30);
        var ruin = Thing<Building_Door>(10);
        var hostDoor = Thing<Building_Door>(40, host);
        var opponentDoor = Thing<Building_Door>(50, opponent);
        var npcDoor = Thing<Building_Door>(60, npc);
        var item = Thing<ThingWithComps>(70);
        var wall = Thing<Building>(80);
        var kit = Thing<ThingWithComps>(90, opponent);
        var hostAllowed = new HashSet<Thing> { natural, item, hostDoor };
        var previousHostAllowed = hostAllowed.ToHashSet();
        var newAllowed = new HashSet<Thing> { kit };
        var input = new Thing[] { natural, hostDoor, item, npcDoor, wall, opponentDoor, ruin };

        SharedMapDoorDefaults.Initialize(input, newAllowed);
        Check(newAllowed.Contains(natural) && newAllowed.Contains(ruin), "Unowned natural and ruin doors must be allowed.");
        Check(!newAllowed.Contains(hostDoor) && !newAllowed.Contains(opponentDoor), "Player-owned doors must not be granted.");
        Check(!newAllowed.Contains(npcDoor), "NPC-owned doors must not be granted.");
        Check(!newAllowed.Contains(item) && !newAllowed.Contains(wall), "Other unowned things must retain their defaults.");
        Check(newAllowed.Contains(kit) && newAllowed.Count == 3, "Existing kit permissions must be preserved.");
        Check(hostAllowed.SetEquals(previousHostAllowed), "The host's allow-list must not change.");
        Check(hostDoor.Faction == host && opponentDoor.Faction == opponent && natural.Faction == null, "Door ownership must not change.");
        Check(newAllowed.Where(t => t is Building_Door).Select(t => t.thingIDNumber).SequenceEqual(new[] { 10, 30 }), "Doors must be inserted in deterministic ID order.");
        SharedMapDoorDefaults.Initialize(input.Reverse(), newAllowed);
        Check(newAllowed.Count == 3, "Initialization must be idempotent.");
        var otherClient = new HashSet<Thing> { kit };
        SharedMapDoorDefaults.Initialize(input.Reverse(), otherClient);
        Check(otherClient.SetEquals(newAllowed), "Input ordering must not change the resulting permissions.");

        var third = (Faction)RuntimeHelpers.GetUninitializedObject(typeof(Faction));
        var relations = typeof(Faction).GetField("relations", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var colonies = new[] { host, opponent, third };
        for (int i = 0; i < colonies.Length; i++)
        {
            var faction = colonies[i];
            faction.loadID = i + 1;
            relations.SetValue(faction, colonies.Where(c => c != faction).Select(c =>
                new FactionRelation(c, FactionRelationKind.Neutral) { baseGoodwill = 0 }).ToList());
        }

        Current.Game = (Game)RuntimeHelpers.GetUninitializedObject(typeof(Game));
        Current.Game.World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
        Current.Game.World.factionManager = new FactionManager();
        Find.FactionManager.AllFactionsListForReading.AddRange(colonies);
        var byId = colonies.ToDictionary(f => f.loadID);
        var offers = new RelationOffers();
        void Update(Faction actor, Faction other, FactionRelationKind kind, RelationOffers.Action action)
        {
            var groups = new AllianceGroups(byId.Keys, (a, b) => byId[a].RelationKindWith(byId[b]));
            if (offers.Update(groups, actor, other, kind, action) != RelationOffers.Result.Changed) return;
            var changes = groups.Changes();
            foreach (var change in changes)
                RelationOffers.Set(byId[change.A], byId[change.B], change.After);
            offers.Prune(groups, changes);
        }

        void Pair(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            Check(a.RelationKindWith(b) == kind && b.RelationKindWith(a) == kind &&
                a.BaseGoodwillWith(b) == goodwill && b.BaseGoodwillWith(a) == goodwill,
                $"Expected {a.loadID} and {b.loadID} to be {kind} in both directions.");
        }

        Update(host, third, FactionRelationKind.Ally, RelationOffers.Action.Choose);
        Check(offers.Pending(host, third)?.kind == FactionRelationKind.Ally, "The alliance offer must be pending before war.");
        Update(host, opponent, FactionRelationKind.Hostile, RelationOffers.Action.Choose);
        Pair(host, opponent, FactionRelationKind.Hostile, -100);
        Update(host, opponent, FactionRelationKind.Neutral, RelationOffers.Action.Choose);
        Update(opponent, host, FactionRelationKind.Ally, RelationOffers.Action.Choose);
        Pair(host, opponent, FactionRelationKind.Hostile, -100);
        Check(offers.Pending(host, third) == null, "Declaring war invalidates outstanding alliance proposals.");
        Check(offers.Pending(host, opponent)?.kind == FactionRelationKind.Neutral && offers.Pending(opponent, host) == null,
            "A counteroffer cannot replace a pending peace proposal.");

        // Legacy saves could contain simultaneous proposals in both directions.
        offers.Propose(opponent.loadID, host.loadID, FactionRelationKind.Ally);
        offers.Propose(host.loadID, third.loadID, FactionRelationKind.Ally);
        var saved = Scribe.saver.DebugOutputFor(offers);
        offers = ReadOffers(saved);
        Check(offers.Pending(host, opponent)?.kind == FactionRelationKind.Neutral &&
            offers.Pending(opponent, host)?.kind == FactionRelationKind.Ally &&
            offers.Pending(host, third)?.kind == FactionRelationKind.Ally, "All three proposals must survive a save.");
        Check(Scribe.saver.DebugOutputFor(offers) == saved, "A reload must preserve proposal order.");
        var rollback = offers.Snapshot();
        offers.Retire(opponent.loadID);
        Check(offers.Pending(host, opponent) == null && offers.Pending(opponent, host) == null &&
            offers.Pending(host, third) != null, "Restart clears both directions without touching other offers.");
        rollback();
        Check(offers.Pending(host, opponent) != null && offers.Pending(opponent, host) != null &&
            offers.Pending(host, third) != null, "Failed creation restores the previous offers.");
        var legacy = ReadOffers("<saveable />");
        Check(legacy.Pending(host, opponent) == null, "Old saves must start without proposals.");
        Update(host, opponent, FactionRelationKind.Ally, RelationOffers.Action.Decline);
        Check(offers.Pending(opponent, host) == null && offers.Pending(host, opponent)?.kind == FactionRelationKind.Neutral,
            "Declining a counteroffer must leave the original proposal intact.");
        Update(host, opponent, FactionRelationKind.Neutral, RelationOffers.Action.Withdraw);
        Update(opponent, host, FactionRelationKind.Neutral, RelationOffers.Action.Accept);
        Pair(host, opponent, FactionRelationKind.Hostile, -100);
        Update(opponent, host, FactionRelationKind.Neutral, RelationOffers.Action.Choose);
        Update(host, opponent, FactionRelationKind.Neutral, RelationOffers.Action.Choose);
        Pair(host, opponent, FactionRelationKind.Hostile, -100);
        Update(host, opponent, FactionRelationKind.Neutral, RelationOffers.Action.Accept);
        Pair(host, opponent, FactionRelationKind.Neutral, 0);
        Pair(host, third, FactionRelationKind.Neutral, 0);
        Check(offers.Pending(host, third) == null, "Making peace invalidates the restored alliance proposal.");
        Update(host, third, FactionRelationKind.Ally, RelationOffers.Action.Choose);
        Update(third, host, FactionRelationKind.Ally, RelationOffers.Action.Accept);
        Pair(host, third, FactionRelationKind.Ally, 100);
        Update(third, host, FactionRelationKind.Neutral, RelationOffers.Action.Choose);
        Pair(host, third, FactionRelationKind.Neutral, 0);
        Update(host, opponent, FactionRelationKind.Ally, RelationOffers.Action.Choose);
        Check(offers.Pending(host, opponent)?.kind == FactionRelationKind.Ally, "The new alliance offer must be pending.");
        Update(opponent, host, FactionRelationKind.Hostile, RelationOffers.Action.Choose);
        Check(offers.Pending(host, opponent) == null, "Declaring hostility must clear previous proposals.");
        Pair(opponent, third, FactionRelationKind.Neutral, 0);

        foreach (var save in saves)
        {
            using var zip = ZipFile.OpenRead(save);
            using var stream = zip.GetEntry("maps/000_0_save")!.Open();
            var doc = new XmlDocument();
            doc.Load(stream);
            var doors = doc.SelectNodes("//thing[def='Door']")!.Cast<XmlNode>()
                .Where(n => n.SelectSingleNode("faction") is not { InnerText.Length: > 0 })
                .ToDictionary(n => "Thing_" + n.SelectSingleNode("id")!.InnerText,
                    n => (Verse.Thing)Thing<Building_Door>(int.Parse(Regex.Match(n.SelectSingleNode("id")!.InnerText, @"\d+$").Value)));
            HashSet<Verse.Thing> Allowed(string factionId) => doc.SelectNodes("//unforbidden")!.Cast<XmlNode>()
                .Single(n => n.ParentNode!.SelectSingleNode("factionId")!.InnerText == factionId).ChildNodes.Cast<XmlNode>()
                .Select(n => doors.TryGetValue(n.InnerText, out var door) ? door : Thing<ThingWithComps>(int.Parse(Regex.Match(n.InnerText, @"\d+$").Value)))
                .ToHashSet();
            var hostSet = Allowed("10");
            var guestSet = Allowed("12");
            var originalHost = hostSet.ToHashSet();
            var originalGuest = guestSet.ToHashSet();
            Check(doors.Count == 16 && hostSet.Count(t => t is Building_Door) == 16 && !guestSet.Any(t => t is Building_Door), "Expected the preserved unpatched 16-door regression fixture.");
            SharedMapDoorDefaults.Initialize(doors.Values, guestSet);
            Check(guestSet.Count(t => t is Building_Door) == 16, "All fixture doors must be allowed for the new faction.");
            Check(originalGuest.IsSubsetOf(guestSet), "All 26 fixture kit permissions must remain.");
            Check(guestSet.Count == originalGuest.Count + 16, "Only the 16 fixture doors may be added.");
            Check(hostSet.SetEquals(originalHost), "The fixture host allow-list must stay unchanged.");
            Console.WriteLine($"{Path.GetFileName(save)}: faction 12 doors 0 -> 16; {originalGuest.Count} existing permissions preserved; host unchanged.");
        }
        Console.WriteLine($"Passed {checks} door and diplomacy checks.");
    }

    static RelationOffers ReadOffers(string xml)
    {
        var document = new XmlDocument();
        document.LoadXml(xml);
        Scribe.mode = LoadSaveMode.LoadingVars;
        Scribe.loader.curXmlParent = document.DocumentElement;
        try
        {
            var offers = new RelationOffers();
            offers.ExposeData();
            return offers;
        }
        finally
        {
            Scribe.mode = LoadSaveMode.Inactive;
            Scribe.loader.curXmlParent = null;
            Scribe.loader.initer.Clear();
        }
    }

    static T Thing<T>(int id, Faction? faction = null) where T : Verse.Thing
    {
        var thing = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        thing.def = (ThingDef)RuntimeHelpers.GetUninitializedObject(typeof(ThingDef));
        thing.def.category = typeof(Building).IsAssignableFrom(typeof(T)) ? ThingCategory.Building : ThingCategory.Item;
        thing.thingIDNumber = id;
        typeof(Verse.Thing).GetField("factionInt", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(thing, faction);
        return thing;
    }
}
