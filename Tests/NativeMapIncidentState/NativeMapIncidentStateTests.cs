using Multiplayer.Client;
using Multiplayer.Client.AsyncTime;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Mp = Multiplayer.Client.Multiplayer;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

var owner = new Faction { loadID = 10 };
var resident = new Faction { loadID = 12 };
var visitor = new Faction { loadID = 13 };
foreach (var faction in new[] { owner, resident, visitor }) Find.FactionManager.factions[faction.loadID] = faction;
Find.FactionManager.ofPlayer = owner;
Mp.WorldComp.active = owner;

Map NewMap()
{
    var map = new Map { ParentFaction = owner };
    map.comp = new MultiplayerMapComp(map);
    map.asyncTime = new AsyncTimeComp(map) { mapTicks = 1234 };
    var initial = FactionMapData.New(owner.loadID, map);
    map.comp.factionData[owner.loadID] = initial;
    map.comp.factionData[resident.loadID] = FactionMapData.New(resident.loadID, map);
    map.comp.SetFaction(owner);
    Mp.game.mapComps.Add(map.comp);
    return map;
}

var map = NewMap();
var ownerData = map.comp.factionData[owner.loadID];
var residentData = map.comp.factionData[resident.loadID];
var captured = FactionMapData.NewFromMap(map, owner.loadID);
Check(captured.storyState == ownerData.storyState, "Capturing the owner preserves native story history by reference.");
Check(captured.damageWatcher == ownerData.damageWatcher, "Capturing the owner preserves the native damage watcher.");
Check(captured.wealthWatcher == ownerData.wealthWatcher, "Capturing the owner preserves its existing native wealth cache.");
Check(residentData.storyState != ownerData.storyState && residentData.storyState.Target == map, "New factions have separate native story states with the real map target.");
Check(residentData.damageWatcher != ownerData.damageWatcher, "New factions have separate native damage totals.");
Check(residentData.wealthWatcher != ownerData.wealthWatcher, "New factions have separate native wealth caches.");
ownerData.storyState.lastFireTicks["raid"] = 456;
Check(residentData.storyState.lastFireTicks.Count == 0, "The owner's native cooldown does not enter another faction's state.");

Scribe.mode = LoadSaveMode.Saving;
Scribe.nodes.Clear();
residentData.ExposeData();
Check(Scribe.nodes["storyState"] == residentData.storyState, "Each deep faction node saves its native story state.");
Check(Scribe.nodes["damageWatcher"] == residentData.damageWatcher, "Each deep faction node saves its native damage watcher.");
Check(!Scribe.nodes.ContainsKey("wealthWatcher"), "Native wealth caches remain unsaved.");
var loaded = new FactionMapData(map);
Scribe.mode = LoadSaveMode.LoadingVars;
loaded.ExposeData();
Check(loaded.storyState == residentData.storyState && loaded.damageWatcher == residentData.damageWatcher, "Saved native managers are retained while loading the faction node.");
Check(loaded.wealthWatcher != residentData.wealthWatcher, "Load creates a fresh wealth cache rather than reviving a stale value.");
Scribe.nodes.Clear();
Scribe.nodes["factionId"] = resident.loadID;
var legacy = new FactionMapData(map);
legacy.ExposeData();
Check(legacy.storyState != null && legacy.storyState.Target == map && legacy.damageWatcher != null, "Legacy faction nodes missing native incident state receive clean native managers.");
Scribe.mode = LoadSaveMode.Inactive;

// A legacy save may have saved a non-owner's zones as its active native fields,
// while the one original story/damage state still belonged to the map owner.
var legacyMap = NewMap();
var originalStory = legacyMap.storyState;
var originalDamage = legacyMap.damageWatcher;
originalStory.lastFireTicks["old raid"] = 987;
originalDamage.DamageTakenEver = 42;
var legacyOwner = legacyMap.comp.factionData[owner.loadID] = FactionMapData.New(owner.loadID, legacyMap);
var savedViewer = legacyMap.comp.factionData[resident.loadID] = FactionMapData.NewFromMap(legacyMap, resident.loadID);
legacyMap.comp.SetFaction(resident);
NativeMapIncidentState.RestoreLegacyOwner(legacyMap.comp, resident.loadID);
Check(legacyOwner.storyState == originalStory && legacyOwner.storyState.lastFireTicks["old raid"] == 987, "Legacy native incident history returns to the physical owner, not the saved viewer.");
Check(legacyOwner.damageWatcher == originalDamage && legacyOwner.damageWatcher.DamageTakenEver == 42, "Legacy accumulated damage remains with its native owner.");
Check(savedViewer.storyState != originalStory && savedViewer.storyState.lastFireTicks.Count == 0, "Another faction does not inherit the owner's legacy cooldowns.");
Check(savedViewer.damageWatcher.DamageTakenEver == 0, "Another faction does not inherit owner damage.");
Check(legacyMap.storyState == savedViewer.storyState && legacyMap.damageWatcher == savedViewer.damageWatcher, "Legacy conversion keeps the saved viewer's map fields consistently selected.");
Find.FactionManager.ofPlayer = resident;
Mp.WorldComp.active = resident;
Scribe.mode = LoadSaveMode.PostLoadInit;
bool postLoadState = false;
NativeFactionStoryStatePostLoad.Prefix(originalStory, ref postLoadState);
Check(postLoadState && Faction.OfPlayer == owner && Mp.WorldComp.active == owner, "The legacy native-node StoryState.PostLoadInit runs as its actual owner, not the saved viewer.");
NativeFactionStoryStatePostLoad.Finalizer(postLoadState);
Check(Faction.OfPlayer == resident && legacyMap.storyState == savedViewer.storyState, "Native population-recording initialization restores the surrounding faction without replacing the saved map selection.");
Find.FactionManager.ofPlayer = owner;
Mp.WorldComp.active = owner;
Scribe.mode = LoadSaveMode.Inactive;
NativeMapIncidentState.RestoreLegacyOwner(map.comp, owner.loadID);
Check(map.storyState == ownerData.storyState, "An owner-active legacy save keeps its native history unchanged.");

var second = NewMap();
second.comp.SetFaction(resident);
using (NativeMapIncidentState.EnterAllMapManagers(resident))
{
    Check(map.storyState == residentData.storyState && map.wealthWatcher == residentData.wealthWatcher, "A resident storyteller selects its map's native history and wealth cache.");
    Check(second.zoneManager == second.comp.factionData[resident.loadID].zoneManager, "The same context is selected on other loaded maps for native global reads.");
    using (NativeMapIncidentState.EnterAllMapManagers(owner))
        Check(map.storyState == ownerData.storyState && second.storyState == second.comp.factionData[owner.loadID].storyState, "Nested map selection can temporarily use another faction.");
    Check(map.storyState == residentData.storyState, "Nested map selection restores the prior receiving faction.");
}
Check(map.storyState == ownerData.storyState && second.storyState == second.comp.factionData[resident.loadID].storyState, "Restoration preserves each map's exact previous manager context, even if global OfPlayer differed.");
Check(Faction.OfPlayer == owner, "Selecting map managers alone does not change the world faction.");
using (NativeMapIncidentState.EnterMapManagers(map, visitor))
    Check(map.storyState == ownerData.storyState, "Missing faction map data does not replace native state.");
using (NativeMapIncidentState.EnterMapManagers(null, resident)) { }
Check(NativeMapIncidentState.WealthFaction(residentData.wealthWatcher) == resident, "Wealth recount resolves the cache's owning faction, not the settlement owner.");
Check(NativeMapIncidentState.WealthFaction(new WealthWatcher(map)) == null, "An unregistered wealth cache does not claim another faction.");
using (NativeMapIncidentState.EnterWealthRecount(residentData.wealthWatcher))
{
    Check(Faction.OfPlayer == resident && Mp.WorldComp.active == resident, "Native recount runs under the cache owner's faction and world managers.");
    Check(map.wealthWatcher == residentData.wealthWatcher && second.wealthWatcher == second.comp.factionData[resident.loadID].wealthWatcher, "Native recount uses the same faction's caches on linked maps.");
}
Check(Faction.OfPlayer == owner && Mp.WorldComp.active == owner && map.wealthWatcher == ownerData.wealthWatcher, "Native recount restores the surrounding world and map contexts.");
var recountScope = NativeMapIncidentState.EnterWealthRecount(residentData.wealthWatcher);
recountScope.Dispose();
recountScope.Dispose();
Check(FactionContext.stack.Count == 0, "Native recount cleanup is idempotent.");

var damagedResident = new Thing { Faction = resident }; // deliberately no map; lethal callbacks may have despawned it
ownerData.damageWatcher.Notify_DamageTaken(damagedResident, 7);
Check(residentData.damageWatcher.DamageTakenEver == 7 && ownerData.damageWatcher.DamageTakenEver == 0, "Owner-context damage is routed only to the damaged resident's native watcher.");
Check(residentData.damageWatcher.nativeCalls == 1 && ownerData.damageWatcher.nativeCalls == 0, "Damage invokes the correct native callback exactly once.");
residentData.damageWatcher.Notify_DamageTaken(new Thing { Faction = owner }, 3);
Check(ownerData.damageWatcher.DamageTakenEver == 3 && residentData.damageWatcher.DamageTakenEver == 7, "Damage routes by the victim even when the receiver belongs to another faction.");
ownerData.damageWatcher.Notify_DamageTaken(new Thing { Faction = visitor }, 9);
Check(ownerData.damageWatcher.DamageTakenEver == 3 && residentData.damageWatcher.DamageTakenEver == 7, "A faction without map state cannot charge damage to a player.");
Check(Faction.OfPlayer == owner && map.damageWatcher == ownerData.damageWatcher, "Damage callback routing restores the original faction and map managers.");

var worker = new IncidentWorker { lastCheckCanRunTick = 100 };
var parms = new IncidentParms { target = map };
NativeFactionIncidentCanFireCache.Cache cacheState = null;
void SelectCache() => NativeFactionIncidentCanFireCache.Prefix(worker, parms, ref cacheState);
SelectCache();
Check(worker.lastCheckCanRunTick == int.MinValue, "The first native eligibility context invalidates an unkeyed cache.");
worker.lastCheckCanRunTick = 100;
worker.lastCanRunResult = true;
NativeFactionIncidentCanFireCache.Postfix(worker, cacheState);
SelectCache();
Check(worker.lastCheckCanRunTick == 100, "Repeated eligibility checks keep native tick caching within the same context.");
Find.FactionManager.ofPlayer = resident;
SelectCache();
Check(worker.lastCheckCanRunTick == int.MinValue, "Another faction cannot reuse this tick's native eligibility result.");
worker.lastCheckCanRunTick = 100;
worker.lastCanRunResult = false;
NativeFactionIncidentCanFireCache.Postfix(worker, cacheState);
parms.target = second;
SelectCache();
Check(worker.lastCheckCanRunTick == int.MinValue, "Another map cannot reuse this tick's native eligibility result.");
Find.FactionManager.ofPlayer = owner;
parms.target = map;
SelectCache();
Check(worker.lastCheckCanRunTick == 100 && worker.lastCanRunResult, "Returning to an earlier faction/target retains its native result without rerolling eligibility.");
Find.FactionManager.ofPlayer = resident;
SelectCache();
Check(worker.lastCheckCanRunTick == 100 && !worker.lastCanRunResult, "Each faction's original same-tick result is restored independently.");

Mp.WorldComp.active = resident;
AsyncWorldTimeComp.tickingWorld = true;
AsyncTimeComp.clock = 9000;
using (IncidentMapContext.Enter(map))
{
    Check(Faction.OfPlayer == resident && Mp.WorldComp.active == resident, "A world-triggered map incident preserves the active storyteller faction and its world state.");
    Check(map.asyncTime.lastReceivingFaction == resident, "Entering map time explicitly preserves the receiving faction instead of selecting the owner.");
    Check(AsyncTimeComp.tickingMap == map && AsyncTimeComp.clock == map.asyncTime.mapTicks, "World-to-map incident work uses native map time.");
    Check(map.storyState == residentData.storyState, "World-to-map eligibility and execution select receiving-faction story history.");
    using (IncidentMapContext.Enter(map))
        Check(map.asyncTime.preCalls == 1, "Nested work on the same map does not re-enter its random/time context.");
    using (IncidentMapContext.Enter(second))
        Check(AsyncTimeComp.tickingMap == second, "Nested incidents can select another target map.");
    Check(AsyncTimeComp.tickingMap == map, "Nested map context restores the previous ticking map, not null.");
}
Check(AsyncTimeComp.tickingMap == null && AsyncTimeComp.clock == 9000, "World-to-map context restores world time and the previous ticking-map state.");
Check(Faction.OfPlayer == resident && Mp.WorldComp.active == resident && map.storyState == ownerData.storyState, "World and map manager contexts restore independently and exactly.");

SharedMapIncidentContext.receiving = owner;
try
{
    using var context = IncidentMapContext.Enter(map);
    Check(Faction.OfPlayer == owner && map.damageWatcher == ownerData.damageWatcher, "An explicit receiving context takes precedence over a surrounding faction.");
    throw new InvalidOperationException("fixture");
}
catch (InvalidOperationException) { }
Check(Faction.OfPlayer == resident && map.storyState == ownerData.storyState && AsyncTimeComp.tickingMap == null, "Exceptional incident work unwinds the explicit receiving context.");
SharedMapIncidentContext.receiving = null;
AsyncWorldTimeComp.tickingWorld = false;
var incidentScope = IncidentMapContext.Enter(map);
incidentScope.Dispose();
incidentScope.Dispose();
Check(FactionContext.stack.Count == 0, "Incident cleanup is idempotent.");

Mp.Client = null;
Check(IncidentMapContext.Enter(map) == null, "Single-player map incident execution is untouched.");
worker.lastCheckCanRunTick = 100;
cacheState = null;
SelectCache();
Check(worker.lastCheckCanRunTick == 100, "Single-player native eligibility caches are untouched.");
Check(NativeFactionDamageTaken.Prefix(ownerData.damageWatcher, damagedResident, 7), "Single-player damage stays on the native path.");
Check(FactionContext.stack.Count == 0, "All production faction contexts are balanced.");
Console.WriteLine($"Passed {checks} native map incident state checks (managed fixtures; live save/rejoin still required).");
