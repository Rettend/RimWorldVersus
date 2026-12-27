using Multiplayer.Client;
using System.Runtime.CompilerServices;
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
foreach (var faction in new[] { owner, resident, visitor })
{
    Find.FactionManager.factions[faction.loadID] = faction;
    Mp.WorldComp.factionData[faction.loadID] = new FactionWorldData();
}
Find.FactionManager.ofPlayer = owner;
Mp.WorldComp.SetFaction(owner);

void CheckWorld(Faction expected)
{
    var data = Mp.WorldComp.factionData[expected.loadID];
    var game = Current.Game;
    Check(Faction.OfPlayer == expected && game.history == data.history && game.storyteller == data.storyteller &&
        game.researchManager == data.researchManager && game.storyWatcher == data.storyWatcher &&
        game.drugPolicyDatabase == data.drugPolicyDatabase && game.outfitDatabase == data.outfitDatabase &&
        game.foodRestrictionDatabase == data.foodRestrictionDatabase && game.playSettings == data.playSettings,
        "World callbacks must select the same faction and managers.");
}
foreach (var viewer in new[] { owner, resident, visitor })
{
    FactionContext.Set(viewer);
    Mp.WorldComp.SetFaction(viewer);
    FactionExtensions.PushFaction(null, visitor, force: true);
    CheckWorld(visitor);
    FactionContext.Push(resident);
    CheckWorld(resident);
    FactionExtensions.PushFaction(null, resident);
    FactionExtensions.PushFaction(null, (Faction)null);
    CheckWorld(resident);
    FactionExtensions.PopFaction();
    FactionExtensions.PopFaction();
    FactionContext.Pop();
    CheckWorld(visitor);
    FactionExtensions.PopFaction();
    CheckWorld(viewer);
}
FactionContext.Set(owner);
Mp.WorldComp.SetFaction(owner);

var quest = new Quest();
var settlement = new QuestTarget { HasWorldObject = true, WorldObject = new RimWorld.Planet.Settlement { Faction = owner } };
quest.QuestLookTargets.Add(settlement);
Check(quest.TryGetPlayerFaction(out var guessed) && guessed == owner, "Unrecorded quests fall back to the settlement.");
quest.RecordOwner(resident);
Scribe.mode = LoadSaveMode.Saving;
quest.ExposeOwner();
var restoredQuest = new Quest();
restoredQuest.QuestLookTargets.Add(settlement);
Scribe.mode = LoadSaveMode.LoadingVars;
restoredQuest.ExposeOwner();
Check(restoredQuest.TryGetPlayerFaction(out var recorded) && recorded == resident, "The saved receiver overrides the shared settlement.");
Scribe.nodes.Clear();
var oldQuest = new Quest();
oldQuest.QuestLookTargets.Add(settlement);
oldQuest.ExposeOwner();
Check(oldQuest.TryGetPlayerFaction(out var fallback) && fallback == owner, "Missing quest owner fields preserve the legacy guess.");
Scribe.mode = LoadSaveMode.Inactive;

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
Check(residentData.dangerWatcher != ownerData.dangerWatcher, "Danger caches are separate for each resident.");
Check(residentData.wealthWatcher != ownerData.wealthWatcher, "New factions have separate native wealth caches.");
ownerData.storyState.lastFireTicks["raid"] = 456;
Check(residentData.storyState.lastFireTicks.Count == 0, "The owner's native cooldown does not enter another faction's state.");

Scribe.mode = LoadSaveMode.Saving;
Scribe.nodes.Clear();
var roofCell = new IntVec3(10, 0, 12);
residentData.tempRoofCells.AddRange([roofCell, roofCell]);
residentData.tempBuildRoofCells.Add(roofCell);
residentData.cleaningAreaId = 101;
Check(ownerData.tempRoofCells.Count == 0 && ownerData.tempBuildRoofCells.Count == 0, "Roof edits stay with the job's faction.");
residentData.ExposeData();
Check(Scribe.nodes["storyState"] == residentData.storyState, "Each deep faction node saves its native story state.");
Check(Scribe.nodes["damageWatcher"] == residentData.damageWatcher, "Each deep faction node saves its native damage watcher.");
Check(!Scribe.nodes.ContainsKey("wealthWatcher"), "Native wealth caches remain unsaved.");
var loaded = new FactionMapData(map);
Scribe.mode = LoadSaveMode.LoadingVars;
loaded.ExposeData();
residentData.tempRoofCells.Clear();
Check(loaded.cleaningAreaId == 101 && ownerData.cleaningAreaId == -1, "The selected cleaning area belongs to just one resident.");
Check(loaded.tempRoofCells.SequenceEqual([roofCell, roofCell]) && loaded.tempBuildRoofCells.SequenceEqual([roofCell]),
    "Pending roof changes survive a deep save, including repeated cells.");
Check(loaded.storyState == residentData.storyState && loaded.damageWatcher == residentData.damageWatcher, "Saved native managers are retained while loading the faction node.");
Check(loaded.wealthWatcher != residentData.wealthWatcher, "Load creates a fresh wealth cache rather than reviving a stale value.");
Scribe.nodes.Clear();
Scribe.nodes["factionId"] = resident.loadID;
var legacy = new FactionMapData(map);
legacy.ExposeData();
Check(legacy.cleaningAreaId == -1, "Old saves default to Home.");
Check(legacy.tempRoofCells.Count == 0 && legacy.tempBuildRoofCells.Count == 0, "Old saves have no pending roof orders.");
Scribe.nodes.Clear();
Scribe.mode = LoadSaveMode.Saving;
ownerData.ExposeModData();
Check(Scribe.nodes.Count == 0, "Maps without pending roof edits need no extra save nodes.");
ownerData.tempRoofCells.Add(roofCell);
ownerData.cleaningAreaId = 102;
ownerData.ExposeModData();
Scribe.mode = LoadSaveMode.LoadingVars;
captured.ExposeModData();
Check(captured.cleaningAreaId == 102, "The active colony saves its own cleaning selection.");
Check(captured.tempRoofCells.SequenceEqual([roofCell]) && captured.tempBuildRoofCells.Count == 0,
    "The active faction restores roof edits separately from native map managers.");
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
Check(NativeMapIncidentState.WealthFaction(savedViewer.wealthWatcher) == resident, "Capturing native managers under a loaded faction node refreshes indexed wealth ownership.");
Find.FactionManager.ofPlayer = resident;
Mp.WorldComp.SetFaction(resident);
Scribe.mode = LoadSaveMode.PostLoadInit;
bool postLoadState = false;
NativeFactionStoryStatePostLoad.Prefix(originalStory, ref postLoadState);
Check(postLoadState && Faction.OfPlayer == owner && Mp.WorldComp.active == owner, "The legacy native-node StoryState.PostLoadInit runs as its actual owner, not the saved viewer.");
NativeFactionStoryStatePostLoad.Finalizer(postLoadState);
Check(Faction.OfPlayer == resident && legacyMap.storyState == savedViewer.storyState, "Native population-recording initialization restores the surrounding faction without replacing the saved map selection.");
Find.FactionManager.ofPlayer = owner;
Mp.WorldComp.SetFaction(owner);
Scribe.mode = LoadSaveMode.Inactive;
NativeMapIncidentState.RestoreLegacyOwner(map.comp, owner.loadID);
Check(map.storyState == ownerData.storyState, "An owner-active legacy save keeps its native history unchanged.");

var second = NewMap();
second.comp.SetFaction(resident);
var beforeFirstTick = new Map { ParentFaction = owner };
beforeFirstTick.comp = new MultiplayerMapComp(beforeFirstTick);
Mp.game.mapComps.Add(beforeFirstTick.comp);
beforeFirstTick.comp.SetNativeManagers(FactionMapData.New(owner.loadID, beforeFirstTick));
beforeFirstTick.comp.factionData[owner.loadID] = FactionMapData.NewFromMap(beforeFirstTick, owner.loadID);
beforeFirstTick.comp.factionData[resident.loadID] = FactionMapData.New(resident.loadID, beforeFirstTick);
beforeFirstTick.damageWatcher.Notify_DamageTaken(new Thing { Faction = resident }, 4);
Check(beforeFirstTick.comp.setCalls == 0 && beforeFirstTick.comp.factionData[resident.loadID].damageWatcher.DamageTakenEver == 4,
    "Newly captured native damage watchers route lethal/despawned callbacks before any MP manager setter or first map tick.");
Mp.game.mapComps.Remove(beforeFirstTick.comp);

var loadingMap = new Map { ParentFaction = owner };
loadingMap.comp = new MultiplayerMapComp(loadingMap);
loadingMap.comp.factionData[owner.loadID] = FactionMapData.New(owner.loadID, loadingMap);
loadingMap.comp.factionData[resident.loadID] = FactionMapData.New(resident.loadID, loadingMap);
loadingMap.comp.SetNativeManagers(loadingMap.comp.factionData[owner.loadID]);
Check(loadingMap.MpComp() == null && NativeMapIncidentState.DamageMap(loadingMap.damageWatcher) == null,
    "A deeply loading map comp is not globally discoverable before its owning Scribe node returns.");
NativeMapIncidentState.RegisterMapManagers(loadingMap.comp); // the production comp's LoadingVars completion hook
Check(NativeMapIncidentState.DamageMap(loadingMap.damageWatcher) == loadingMap.comp,
    "Load completion indexes native callback receivers directly before global map registration or manager selection.");
loadingMap.damageWatcher.Notify_DamageTaken(new Thing { Faction = resident }, 5);
Check(loadingMap.comp.setCalls == 0 && loadingMap.comp.factionData[resident.loadID].damageWatcher.DamageTakenEver == 5,
    "A loaded native damage receiver routes the first callback without relying on any prior SetFactionData call.");

var replacedMap = NewMap();
var removedData = replacedMap.comp.factionData[owner.loadID];
var replacementData = FactionMapData.New(owner.loadID, replacedMap);
replacementData.zoneManager = removedData.zoneManager; // native load can preserve a manager while replacing its faction wrapper
replacedMap.comp.factionData[owner.loadID] = replacementData;
replacedMap.comp.SetNativeManagers(replacementData);
using (NativeMapIncidentState.EnterMapManagers(replacedMap, resident)) { }
Check(NativeMapIncidentState.IsSelected(replacedMap, replacementData),
    "A cached zone lookup restores the current loaded faction wrapper, not a removed wrapper with the same native zone manager.");
Check(NativeMapIncidentState.WealthFaction(removedData.wealthWatcher) == null,
    "A removed faction wrapper's wealth watcher does not keep claiming its previous faction through the ownership index.");
Check(NativeFactionDamageTaken.Prefix(removedData.damageWatcher, new Thing { Faction = resident }, 1),
    "A removed faction wrapper's damage watcher no longer reroutes native callbacks to the replacement map state.");
Mp.game.mapComps.Remove(replacedMap.comp);
using (NativeMapIncidentState.EnterAllMapManagers(resident))
{
    Check(map.dangerWatcher == residentData.dangerWatcher, "A resident selects its own danger cache.");
    Check(map.storyState == residentData.storyState && map.wealthWatcher == residentData.wealthWatcher, "A resident storyteller selects its map's native history and wealth cache.");
    Check(second.zoneManager == second.comp.factionData[resident.loadID].zoneManager, "The same context is selected on other loaded maps for native global reads.");
    using (NativeMapIncidentState.EnterAllMapManagers(owner))
        Check(map.storyState == ownerData.storyState && second.storyState == second.comp.factionData[owner.loadID].storyState, "Nested map selection can temporarily use another faction.");
    Check(map.storyState == residentData.storyState, "Nested map selection restores the prior receiving faction.");
}
Check(map.storyState == ownerData.storyState && second.storyState == second.comp.factionData[resident.loadID].storyState, "Restoration preserves each map's exact previous manager context, even if global OfPlayer differed.");
Check(Faction.OfPlayer == owner, "Selecting map managers alone does not change the world faction.");
Check(legacyMap.storyState == savedViewer.storyState, "Manager lookup follows a newly loaded faction node even when it wraps an already indexed native zone manager.");
int selectedCalls = map.comp.setCalls;
using (NativeMapIncidentState.EnterAllMapManagers(owner))
{
    int nestedCalls = map.comp.setCalls;
    using (NativeMapIncidentState.EnterAllMapManagers(owner)) { }
    Check(map.comp.setCalls == nestedCalls, "Nested same-faction all-map scopes do not reapply managers.");
}
Check(map.comp.setCalls == selectedCalls, "An already selected map is not needlessly switched on entry or exit.");
using (NativeMapIncidentState.EnterMapManagers(map, owner))
    map.storyState = new StoryState(map);
Check(map.storyState == ownerData.storyState, "Cleanup restores direct callback mutations even when the zone manager was not replaced.");
second.comp.throwOnNextSet = true;
try
{
    using var failed = NativeMapIncidentState.EnterAllMapManagers(owner);
    throw new Exception("The failing map selection was not reached.");
}
catch (InvalidOperationException) { }
Check(map.storyState == ownerData.storyState && legacyMap.storyState == savedViewer.storyState && second.storyState == second.comp.factionData[resident.loadID].storyState,
    "A failed all-map entry restores every map selected before the failure.");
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
try
{
    using var failed = NativeMapIncidentState.EnterWealthRecount(residentData.wealthWatcher);
    throw new InvalidOperationException("recount fixture");
}
catch (InvalidOperationException) { }
Check(Faction.OfPlayer == owner && Mp.WorldComp.active == owner && map.storyState == ownerData.storyState,
    "Exceptional wealth recount restores the faction, world managers, and all map managers.");

var damagedResident = new Thing { Faction = resident }; // deliberately no map; lethal callbacks may have despawned it
ownerData.damageWatcher.Notify_DamageTaken(damagedResident, 7);
Check(residentData.damageWatcher.DamageTakenEver == 7 && ownerData.damageWatcher.DamageTakenEver == 0, "Owner-context damage is routed only to the damaged resident's native watcher.");
Check(residentData.damageWatcher.nativeCalls == 1 && ownerData.damageWatcher.nativeCalls == 0, "Damage invokes the correct native callback exactly once.");
residentData.damageWatcher.Notify_DamageTaken(new Thing { Faction = owner }, 3);
Check(ownerData.damageWatcher.DamageTakenEver == 3 && residentData.damageWatcher.DamageTakenEver == 7, "Damage routes by the victim even when the receiver belongs to another faction.");
ownerData.damageWatcher.Notify_DamageTaken(new Thing { Faction = visitor }, 9);
Check(ownerData.damageWatcher.DamageTakenEver == 3 && residentData.damageWatcher.DamageTakenEver == 7, "A faction without map state cannot charge damage to a player.");
Check(Faction.OfPlayer == owner && map.damageWatcher == ownerData.damageWatcher, "Damage callback routing restores the original faction and map managers.");
var loadedComps = Mp.game.mapComps;
Mp.game.mapComps = new();
ownerData.damageWatcher.Notify_DamageTaken(damagedResident, 2);
Mp.game.mapComps = loadedComps;
Check(residentData.damageWatcher.DamageTakenEver == 9, "Damage resolves a registered receiver without consulting the loaded-map list, even after lethal despawning.");
residentData.damageWatcher.throwNext = true;
try { ownerData.damageWatcher.Notify_DamageTaken(damagedResident, 1); }
catch (InvalidOperationException) { }
Check(Faction.OfPlayer == owner && FactionContext.stack.Count == 0, "A throwing native damage callback restores the surrounding faction.");
ownerData.damageWatcher.Notify_DamageTaken(damagedResident, 1);
Check(residentData.damageWatcher.DamageTakenEver == 10, "A failed native damage callback does not leave the routing guard enabled.");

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

var randomWorker = new IncidentWorker();
AsyncTimeComp.clock = 200;
AsyncTimeComp.randomState = 0;
Find.FactionManager.ofPlayer = owner;
bool firstResult = randomWorker.CanFireNow(new IncidentParms { target = map });
Find.FactionManager.ofPlayer = resident;
randomWorker.CanFireNow(new IncidentParms { target = map });
randomWorker.CanFireNow(new IncidentParms { target = second });
Find.FactionManager.ofPlayer = owner;
Check(randomWorker.CanFireNow(new IncidentParms { target = map }) == firstResult && randomWorker.subCalls == 3 && AsyncTimeComp.randomState == 3,
    "Returning to a faction and target in the same tick does not rerun native eligibility or consume random state.");
AsyncTimeComp.clock++;
randomWorker.CanFireNow(new IncidentParms { target = map });
Check(randomWorker.subCalls == 4 && AsyncTimeComp.randomState == 4, "A new tick still runs native eligibility at its original cadence.");
Find.FactionManager.ofPlayer = resident;

Mp.WorldComp.SetFaction(resident);
AsyncWorldTimeComp.tickingWorld = true;
AsyncTimeComp.clock = 9000;
AsyncTimeComp.randomState = 90;
map.asyncTime.randState = 10;
second.asyncTime.randState = 20;
using (IncidentMapContext.Enter(map))
{
    Check(Faction.OfPlayer == resident && Mp.WorldComp.active == resident, "A world-triggered map incident preserves the active storyteller faction and its world state.");
    Check(map.asyncTime.lastReceivingFaction == resident, "Entering map time explicitly preserves the receiving faction instead of selecting the owner.");
    Check(AsyncTimeComp.tickingMap == map && AsyncTimeComp.clock == map.asyncTime.mapTicks, "World-to-map incident work uses native map time.");
    Check(map.storyState == residentData.storyState, "World-to-map eligibility and execution select receiving-faction story history.");
    int nestedSets = map.comp.setCalls;
    int nestedWorldSets = Mp.WorldComp.setCalls;
    using (IncidentMapContext.Enter(map))
        Check(map.asyncTime.preCalls == 1 && map.comp.setCalls == nestedSets && Mp.WorldComp.setCalls == nestedWorldSets,
            "Matching nested work does not re-enter its random/time context or reapply map or world managers.");
    var ownerWorld = Mp.WorldComp.factionData[owner.loadID];
    var residentWorld = Mp.WorldComp.factionData[resident.loadID];
    var mismatches = new Action[]
    {
        () => Current.Game.storyteller = ownerWorld.storyteller,
        () => Current.Game.storyWatcher = ownerWorld.storyWatcher,
        () => Current.Game.history = ownerWorld.history,
        () => Current.Game.researchManager = ownerWorld.researchManager,
        () => Current.Game.drugPolicyDatabase = ownerWorld.drugPolicyDatabase,
        () => Current.Game.outfitDatabase = ownerWorld.outfitDatabase,
        () => Current.Game.foodRestrictionDatabase = ownerWorld.foodRestrictionDatabase,
        () => Current.Game.playSettings = ownerWorld.playSettings
    };
    foreach (var mismatch in mismatches)
    {
        mismatch();
        int factionDepth = FactionContext.stack.Count;
        using (IncidentMapContext.Enter(map))
        {
            Check(Current.Game.storyteller == residentWorld.storyteller && Current.Game.storyWatcher == residentWorld.storyWatcher &&
                Current.Game.history == residentWorld.history && Current.Game.researchManager == residentWorld.researchManager &&
                Current.Game.drugPolicyDatabase == residentWorld.drugPolicyDatabase && Current.Game.outfitDatabase == residentWorld.outfitDatabase &&
                Current.Game.foodRestrictionDatabase == residentWorld.foodRestrictionDatabase && Current.Game.playSettings == residentWorld.playSettings,
                "Nested work repairs mismatched world-manager identities even when OfPlayer and every map manager already match.");
            Check(FactionContext.stack.Count == factionDepth + 1 && map.asyncTime.preCalls == 1 && map.comp.setCalls == nestedSets && AsyncTimeComp.randomState == 10,
                "A nested world-manager repair forces only the world faction, without touching native map managers, clock, or RNG.");
        }
        Check(FactionContext.stack.Count == factionDepth && Faction.OfPlayer == resident && map.storyState == residentData.storyState,
            "Nested world-manager repair restores the faction stack without disturbing the independent map context.");
    }
    using (IncidentMapContext.Enter(map))
        map.damageWatcher = new DamageWatcher();
    Check(map.damageWatcher == residentData.damageWatcher, "A deduplicated nested incident still restores callback changes before returning to the outer incident.");
    AsyncTimeComp.randomState++;
    using (IncidentMapContext.Enter(second))
    {
        Check(AsyncTimeComp.tickingMap == second, "Nested incidents can select another target map.");
        Check(AsyncTimeComp.randomState == 20, "Nested incidents select the target map's native random stream.");
        AsyncTimeComp.randomState++;
    }
    Check(AsyncTimeComp.tickingMap == map, "Nested map context restores the previous ticking map, not null.");
    Check(AsyncTimeComp.randomState == 11 && second.asyncTime.randState == 21, "Nested incidents save their map's random state and restore the outer map's random state.");
}
Check(AsyncTimeComp.tickingMap == null && AsyncTimeComp.clock == 9000, "World-to-map context restores world time and the previous ticking-map state.");
Check(AsyncTimeComp.randomState == 90 && map.asyncTime.randState == 11, "World-to-map context saves native map RNG advancement and restores the world stream.");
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
map.comp.throwOnNextSet = true;
try
{
    using var failed = IncidentMapContext.Enter(map);
    throw new Exception("The failing incident entry was not reached.");
}
catch (InvalidOperationException) { }
Check(Faction.OfPlayer == resident && Mp.WorldComp.active == resident && FactionContext.stack.Count == 0 &&
    map.storyState == ownerData.storyState && AsyncTimeComp.tickingMap == null && AsyncTimeComp.clock == 9000,
    "A failed incident manager selection unwinds its already-pushed faction and preserves the map and clock.");
AsyncWorldTimeComp.tickingWorld = false;
var incidentScope = IncidentMapContext.Enter(map);
incidentScope.Dispose();
incidentScope.Dispose();
Check(FactionContext.stack.Count == 0, "Incident cleanup is idempotent.");

// Warm all nesting depths and collection capacities before measuring hot paths.
void ExerciseScopes()
{
    using (NativeMapIncidentState.EnterAllMapManagers(resident))
    {
        using (NativeMapIncidentState.EnterAllMapManagers(resident)) { }
        using (NativeMapIncidentState.EnterAllMapManagers(owner)) { }
    }
    using (NativeMapIncidentState.EnterMapManagers(map, resident)) { }
    using (NativeMapIncidentState.EnterWealthRecount(residentData.wealthWatcher)) { }
    using (IncidentMapContext.Enter(map))
        using (IncidentMapContext.Enter(map)) { }
}
for (int i = 0; i < 32; i++) ExerciseScopes();
long allocationStart = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 512; i++) ExerciseScopes();
long scopeBytes = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
Check(scopeBytes == 0, $"Warm manager, recount, and incident scopes allocate no managed memory; allocated {scopeBytes} bytes.");
var damageFixture = new Thing { Faction = resident };
allocationStart = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 512; i++) ownerData.damageWatcher.Notify_DamageTaken(damageFixture, 0);
Check(GC.GetAllocatedBytesForCurrentThread() == allocationStart, "Registered damage callbacks allocate no managed memory.");
SelectCache();
allocationStart = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 512; i++)
{
    SelectCache();
    NativeFactionIncidentCanFireCache.Postfix(worker, cacheState);
}
Check(GC.GetAllocatedBytesForCurrentThread() == allocationStart, "Repeated faction/target eligibility cache selection allocates no managed memory.");

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference CacheTarget(IncidentWorker worker)
{
    var target = new Map();
    NativeFactionIncidentCanFireCache.Cache state = null;
    NativeFactionIncidentCanFireCache.Prefix(worker, new IncidentParms { target = target }, ref state);
    NativeFactionIncidentCanFireCache.Postfix(worker, state);
    return new WeakReference(target);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference CacheGame(IncidentWorker worker, Map target)
{
    var previous = Mp.game;
    var game = Mp.game = new MultiplayerGame();
    NativeFactionIncidentCanFireCache.Cache state = null;
    NativeFactionIncidentCanFireCache.Prefix(worker, new IncidentParms { target = target }, ref state);
    NativeFactionIncidentCanFireCache.Postfix(worker, state);
    Mp.game = previous;
    return new WeakReference(game);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference CacheFaction(IncidentWorker worker, Map target)
{
    var previous = Find.FactionManager.ofPlayer;
    var faction = Find.FactionManager.ofPlayer = new Faction { loadID = 999 };
    NativeFactionIncidentCanFireCache.Cache state = null;
    NativeFactionIncidentCanFireCache.Prefix(worker, new IncidentParms { target = target }, ref state);
    NativeFactionIncidentCanFireCache.Postfix(worker, state);
    Find.FactionManager.ofPlayer = previous;
    return new WeakReference(faction);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference CacheWorker(Map target)
{
    var temporaryWorker = new IncidentWorker();
    NativeFactionIncidentCanFireCache.Cache state = null;
    NativeFactionIncidentCanFireCache.Prefix(temporaryWorker, new IncidentParms { target = target }, ref state);
    NativeFactionIncidentCanFireCache.Postfix(temporaryWorker, state);
    return new WeakReference(temporaryWorker);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference ExerciseRemovedMap(Faction owner, Faction resident, IncidentWorker worker)
{
    var temporaryMap = new Map { ParentFaction = owner };
    temporaryMap.comp = new MultiplayerMapComp(temporaryMap);
    temporaryMap.asyncTime = new AsyncTimeComp(temporaryMap);
    temporaryMap.comp.factionData[owner.loadID] = FactionMapData.New(owner.loadID, temporaryMap);
    temporaryMap.comp.factionData[resident.loadID] = FactionMapData.New(resident.loadID, temporaryMap);
    temporaryMap.comp.SetFaction(owner);
    Mp.game.mapComps.Add(temporaryMap.comp);
    using (NativeMapIncidentState.EnterAllMapManagers(resident)) { }
    using (NativeMapIncidentState.EnterMapManagers(temporaryMap, resident)) { }
    using (NativeMapIncidentState.EnterWealthRecount(temporaryMap.comp.factionData[resident.loadID].wealthWatcher)) { }
    using (IncidentMapContext.Enter(temporaryMap)) { }
    NativeFactionIncidentCanFireCache.Cache state = null;
    NativeFactionIncidentCanFireCache.Prefix(worker, new IncidentParms { target = temporaryMap }, ref state);
    NativeFactionIncidentCanFireCache.Postfix(worker, state);
    Mp.game.mapComps.Remove(temporaryMap.comp);
    return new WeakReference(temporaryMap);
}

var deadTarget = CacheTarget(worker);
var deadGame = CacheGame(worker, map);
var deadFaction = CacheFaction(worker, map);
var deadWorker = CacheWorker(map);
var deadMap = ExerciseRemovedMap(owner, resident, worker);
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
Check(!deadTarget.IsAlive, "A long-lived worker and active game do not retain discarded incident targets.");
Check(!deadGame.IsAlive, "A def-owned worker does not retain a previous multiplayer game, even when its target remains live.");
Check(!deadFaction.IsAlive, "An active game and target do not retain discarded factions through eligibility caches.");
Check(!deadWorker.IsAlive, "An active game and target do not retain discarded incident workers.");
Check(!deadMap.IsAlive, "Pooled manager, recount, and incident scopes and manager indexes release removed maps.");
GC.KeepAlive(worker);
GC.KeepAlive(map);
GC.KeepAlive(Mp.game);

Mp.Client = null;
Check(IncidentMapContext.Enter(map) == null, "Single-player map incident execution is untouched.");
worker.lastCheckCanRunTick = 100;
cacheState = null;
SelectCache();
Check(worker.lastCheckCanRunTick == 100, "Single-player native eligibility caches are untouched.");
Check(NativeFactionDamageTaken.Prefix(ownerData.damageWatcher, damagedResident, 7), "Single-player damage stays on the native path.");
Check(FactionContext.stack.Count == 0, "All production faction contexts are balanced.");
Console.WriteLine($"Passed {checks} native map incident state checks (managed fixtures; live save/rejoin still required).");
