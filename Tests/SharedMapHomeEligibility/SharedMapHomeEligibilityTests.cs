using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Mp = Multiplayer.Client.Multiplayer;

// Fast tests of the production guard and tag adapter using managed fixtures.
// A real two-client test is still required for native incident behavior.
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

var owner = new Faction { loadID = 10 };
var resident = new Faction { loadID = 12 };
var visitor = new Faction { loadID = 13 };
var spectator = new Faction { loadID = 11 };
var settlement = new Settlement { Faction = owner };
var map = new Map { uniqueID = 0, info = new MapInfo { parent = settlement } };
Find.Maps.Add(map);
var starts = Find.World.starts.starts;
starts.Add(new SharedMapFactionStart { factionId = resident.loadID, mapId = map.uniqueID });
Mp.game.worldComp.spectatorFaction = spectator;
Mp.RealPlayerFaction = owner;
Faction.OfPlayer = resident;

bool Home() => SharedMapHomeEligibility.IsResidentHome(map);
Check(Home(), "A saved non-owner resident is home without any present-pawn requirement.");
Mp.RealPlayerFaction = spectator;
Check(Home(), "A spectator client's identity must not affect a resident simulation pass.");
Faction.OfPlayer = visitor;
Check(!Home(), "A visiting faction without a saved start must not become a resident.");
starts.Add(new SharedMapFactionStart { factionId = visitor.loadID, mapId = 9 });
Check(!Home(), "A resident of another map must not become home here.");
Faction.OfPlayer = owner;
Check(!Home(), "Real ownership remains the native path, not the extension.");
bool nativeHome = true;
SharedMapHomeMapPatch.Postfix(map, ref nativeHome);
Check(nativeHome, "An existing native home result must be preserved.");
Faction.OfPlayer = spectator;
starts.Add(new SharedMapFactionStart { factionId = spectator.loadID, mapId = map.uniqueID });
Check(!Home(), "Even a stale spectator start must not grant residence.");
Faction.OfPlayer = resident;
resident.defeated = true;
Check(!Home(), "A defeated resident must not regain home eligibility from a saved start.");
resident.defeated = false;
resident.IsPlayer = false;
Check(!Home(), "Non-player factions must not gain home eligibility.");
resident.IsPlayer = true;
Faction.OfPlayer = null;
Check(!Home(), "Missing simulation factions are ineligible.");
Faction.OfPlayer = resident;
Check(!SharedMapHomeEligibility.IsResidentHome(null), "Null maps are ineligible.");
map.info = null;
Check(!Home(), "A map without info is ineligible.");
map.info = new MapInfo();
Check(!Home(), "A map without a parent is ineligible.");
map.info.parent = new MapParent { Faction = owner };
Check(!Home(), "Other map-parent types cannot use a settlement start.");
map.info.parent = settlement;
settlement.def.canBePlayerHome = false;
Check(!Home(), "A non-home-capable settlement cannot become home.");
settlement.def = null;
Check(!Home(), "Missing parent definitions are ineligible.");
settlement.def = new WorldObjectDef();
settlement.Faction = visitor;
visitor.IsPlayer = false;
Check(!Home(), "A start cannot promote an NPC-owned settlement.");
visitor.IsPlayer = true;
settlement.Faction = null;
Check(!Home(), "A start cannot promote an ownerless settlement.");
settlement.Faction = owner;
map.IsPocketMap = true;
Check(!Home(), "A stale start cannot promote a pocket map.");
map.IsPocketMap = false;
map.Disposed = true;
Check(!Home(), "Disposed maps are ineligible.");
map.Disposed = false;
Find.Maps.Remove(map);
Check(!Home(), "Unloaded maps are ineligible.");
Find.Maps.Add(map);
Mp.game.gameComp.multifaction = false;
Check(!Home(), "Ordinary same-faction multiplayer remains unchanged.");
Mp.game.gameComp.multifaction = true;
var game = Current.Game;
Current.Game = null;
Check(!Home(), "Missing games/maps during load are ineligible.");
var unavailable = new[] { IncidentTargetTagDefOf.Map_Misc };
Check(ReferenceEquals(SharedMapHomeSettlementTagsPatch.Postfix(unavailable, settlement), unavailable),
    "Settlement tags do not look up a map without a game.");
Current.Game = game;
var world = Find.World;
Find.World = null;
Check(!Home(), "Missing worlds during load are ineligible.");
Find.World = world;
Mp.Client = null;
Check(!Home(), "Single-player eligibility remains unchanged even with saved starts.");
var misc = new[] { IncidentTargetTagDefOf.Map_Misc };
Check(ReferenceEquals(SharedMapHomeSettlementTagsPatch.Postfix(misc, settlement), misc), "Single-player tags remain unchanged.");
Mp.Client = new object();
Find.World.starts.starts = null;
Check(!Home(), "Older saves without starts cannot invent residence.");
Find.World.starts.starts = [new SharedMapFactionStart { factionId = 12, mapId = 0 }];
Check(Home(), "Reloaded numeric start IDs establish residence without new state.");
bool addedHome = false;
SharedMapHomeMapPatch.Postfix(map, ref addedHome);
Check(addedHome, "The native home getter is extended for the active resident.");
Check(settlement.Faction == owner, "Home recognition must not change real settlement ownership.");

Find.World.starts.starts.Insert(0, null);
Check(Home(), "Null saved starts are skipped without hiding a later resident match.");
Find.World.starts.starts.RemoveAt(1);
Check(!Home(), "A list containing only null starts cannot establish residence.");
Find.World.starts.starts.Clear();
Check(!Home(), "An empty start list cannot establish residence.");
Find.World.starts.starts.Add(new SharedMapFactionStart { factionId = resident.loadID, mapId = map.uniqueID });

void CheckHomeAllocations(Map target, string name)
{
    for (int i = 0; i < 10_000; i++)
        SharedMapHomeEligibility.IsResidentHome(target);
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 10_000; i++)
        SharedMapHomeEligibility.IsResidentHome(target);
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Check(allocated == 0, $"{name}: allocated {allocated} bytes.");
}
CheckHomeAllocations(null, "Null-map early exits must not allocate");
Mp.Client = null;
CheckHomeAllocations(map, "Inactive-client early exits must not allocate");
Mp.Client = new object();
CheckHomeAllocations(map, "Resident saved-start matches must not allocate");
Faction.OfPlayer = visitor;
CheckHomeAllocations(map, "Saved-start misses must not allocate");
Faction.OfPlayer = resident;

var extra = new IncidentTargetTagDef();
Check(!SharedMapHomeEligibility.SuppressForeignHome(settlement), "The storyteller filter preserves the resident's home tag.");
var tags = SharedMapHomeSettlementTagsPatch.Postfix([extra, IncidentTargetTagDefOf.Map_Misc], settlement).ToList();
Check(tags.SequenceEqual([extra, IncidentTargetTagDefOf.Map_PlayerHome]), "Resident tags replace Map_Misc and preserve extra tags.");
Check(SharedMapHomeSettlementTagsPatch.Postfix([], settlement).SequenceEqual([IncidentTargetTagDefOf.Map_PlayerHome]),
    "Home is added even if the old Map_Misc filter already removed the visiting tag.");
tags = SharedMapHomeEligibility.HomeTags([IncidentTargetTagDefOf.Map_PlayerHome, extra, IncidentTargetTagDefOf.Map_PlayerHome]).ToList();
Check(tags.SequenceEqual([IncidentTargetTagDefOf.Map_PlayerHome, extra]), "Home tags are not duplicated.");
Check(SharedMapHomeEligibility.HomeTags(tags).SequenceEqual(tags), "Tag conversion is idempotent.");
Faction.OfPlayer = visitor;
Check(SharedMapHomeEligibility.SuppressForeignHome(settlement), "A visitor cannot inherit a defeated owner's home tag.");
Check(ReferenceEquals(SharedMapHomeSettlementTagsPatch.Postfix(misc, settlement), misc), "Visitors retain the existing native/filter tag path.");
Faction.OfPlayer = owner;
Check(!SharedMapHomeEligibility.SuppressForeignHome(settlement), "The owner's home tag stays native.");
Check(ReferenceEquals(SharedMapHomeSettlementTagsPatch.Postfix(misc, settlement), misc), "Owner tag handling remains entirely native.");
Console.WriteLine($"Passed {checks} shared-map home eligibility checks (managed fixtures, not a live game).");
