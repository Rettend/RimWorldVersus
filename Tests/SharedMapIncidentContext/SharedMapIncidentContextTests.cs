using System.Reflection;
using HarmonyLib;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using Mp = Multiplayer.Client.Multiplayer;

// These use Harmony 2.4.2 and linked production files with managed
// engine fixtures. They do not establish native two-client gameplay behavior.
int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}

Faction Player(int id) => new() { loadID = id, def = new FactionDef { isPlayer = true } };
var owner = Player(10);
var resident = Player(12);
var visitor = Player(14);
var spectator = Player(11);
var npc = new Faction { loadID = 1 };
var otherNpc = new Faction { loadID = 2 };
Find.FactionManager.factions = [owner, resident, visitor, spectator, npc, otherNpc];
Mp.game.worldComp.spectatorFaction = spectator;
Mp.RealPlayerFaction = spectator;
var settlement = new Settlement { Faction = owner };
var map = new Map { uniqueID = 0, info = new MapInfo { parent = settlement } };
map.multiplayer = new MultiplayerMapComp(map);
map.lordManager = new LordManager(map);
Find.Maps.Add(map);
Find.World.starts.starts = [new SharedMapFactionStart { factionId = resident.loadID, mapId = map.uniqueID }];
foreach (var faction in new[] { owner, resident, visitor, spectator })
{
    map.multiplayer.factionData[faction.loadID] = new FactionMapData();
    Mp.WorldComp.factionData[faction.loadID] = new FactionWorldData();
}

void ResetContext(Faction global = null, Faction mapFaction = null, Faction worldFaction = null)
{
    FactionContext.Set(global ?? owner);
    map.multiplayer.SetFaction(mapFaction ?? global ?? owner);
    Mp.WorldComp.SetFaction(worldFaction ?? global ?? owner);
}

void Context(Faction expected)
{
    Check(Faction.OfPlayer == expected, "The receiving faction must be the simulation faction.");
    Check(SharedMapIncidentContext.ReceivingFaction(map) == expected, "Only the receiving map has an explicit incident scope.");
    Check(SharedMapIncidentContext.ReceivingFaction(new Map()) == null, "Context must not leak to a different map.");
    var data = map.multiplayer.factionData[expected.loadID];
    Check(ReferenceEquals(map.designationManager, data.designationManager), "Map managers must follow the receiver.");
    Check(ReferenceEquals(map.wealthWatcher, data.wealthWatcher), "Visitor gift wealth must follow the receiver.");
    Check(ReferenceEquals(map.damageWatcher, data.damageWatcher), "Raid satisfaction damage must follow the receiver.");
    Check(ReferenceEquals(map.storyState, data.storyState), "Map story state must follow the receiver.");
    Check(ReferenceEquals(Current.Game.storyteller, Mp.WorldComp.factionData[expected.loadID].storyteller), "World storyteller/difficulty must follow the receiver.");
    Check(settlement.Faction == owner, "Real settlement ownership must never be spoofed.");
}

void Restored(Faction global = null, Faction mapFaction = null, Faction worldFaction = null)
{
    Check(FactionContext.stack.Count == 0, "Every receiving and existing NPC faction push must be balanced.");
    Check(Faction.OfPlayer == (global ?? owner), "The previous global faction must be restored.");
    Check(ReferenceEquals(map.designationManager, map.multiplayer.factionData[(mapFaction ?? global ?? owner).loadID].designationManager),
        "Restore the previous map context even when it differed from OfPlayer.");
    Check(ReferenceEquals(Current.Game.storyteller, Mp.WorldComp.factionData[(worldFaction ?? global ?? owner).loadID].storyteller),
        "Restore the previous world context even when it differed from OfPlayer.");
    Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "There must be no receiving scope outside tracked execution.");
}

ResetContext();
Check(SharedMapIncidentContext.IsSharedResident(map, owner), "A shared map's real owner is an eligible receiver.");
Check(SharedMapIncidentContext.IsSharedResident(map, resident), "Saved non-owner starts are resident receivers even with no colonists present.");
Check(!SharedMapIncidentContext.IsSharedResident(map, visitor), "Visiting pawns / unrelated player factions do not establish residence.");
Check(!SharedMapIncidentContext.IsSharedResident(map, spectator), "A spectator is not a receiving colony.");
Check(!SharedMapIncidentContext.IsSharedResident(map, npc), "The NPC source is not a receiving colony.");
var starts = Find.World.starts.starts;
Find.World.starts.starts = [
    new SharedMapFactionStart { factionId = npc.loadID, mapId = map.uniqueID },
    new SharedMapFactionStart { factionId = visitor.loadID, mapId = map.uniqueID },
    .. starts
];
int residentLookups = Find.FactionManager.lookups;
Check(SharedMapIncidentContext.IsSharedResident(map, resident), "A matching saved start remains resident after unrelated starts.");
Check(Find.FactionManager.lookups - residentLookups == 1, "A non-owner's residency scan must resolve only its own matching start.");
Check(!SharedMapIncidentContext.IsSharedResident(map, Player(resident.loadID)), "A stale faction object cannot inherit another live faction's start merely by ID.");
Find.World.starts.starts = [];
Check(!SharedMapIncidentContext.IsSharedResident(map, owner), "Ordinary owner-only settlements retain existing behavior.");
Find.World.starts.starts = [new SharedMapFactionStart { factionId = resident.loadID, mapId = 9 }];
Check(!SharedMapIncidentContext.IsSharedResident(map, resident), "A start on another map does not establish residence here.");
Find.World.starts.starts = starts;
resident.defeated = true;
Check(!SharedMapIncidentContext.IsSharedResident(map, resident), "Defeated residents are ineligible.");
Check(!SharedMapIncidentContext.IsSharedResident(map, owner), "A defeated non-owner does not make an owner-only map shared.");
resident.defeated = false;
map.IsPocketMap = true;
Check(!SharedMapIncidentContext.IsSharedResident(map, owner), "Pocket maps are not shared settlements.");
map.IsPocketMap = false;
map.Disposed = true;
Check(!SharedMapIncidentContext.IsSharedResident(map, owner), "Disposed maps are not eligible.");
map.Disposed = false;
Find.Maps.Remove(map);
Check(!SharedMapIncidentContext.IsSharedResident(map, resident), "Unloaded maps are not eligible.");
Find.Maps.Add(map);
settlement.def.canBePlayerHome = false;
Check(!SharedMapIncidentContext.IsSharedResident(map, resident), "A saved start cannot promote a non-home-capable settlement.");
settlement.def.canBePlayerHome = true;
settlement.Faction = npc;
Check(!SharedMapIncidentContext.IsSharedResident(map, resident), "A saved start cannot promote an NPC settlement.");
settlement.Faction = owner;
Mp.game.gameComp.multifaction = false;
Check(!SharedMapIncidentContext.IsSharedResident(map, owner), "Ordinary same-faction multiplayer remains unchanged.");
Mp.game.gameComp.multifaction = true;
Mp.Client = null;
Check(!SharedMapIncidentContext.IsSharedResident(map, resident), "Single player remains unchanged.");
Mp.Client = new object();
Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Eligibility alone must never create an execution scope.");

new Harmony("shared-map-incident-context-fixtures").PatchAll(Assembly.GetExecutingAssembly());
var visitorWorker = new IncidentWorker_VisitorGroup { def = IncidentDefOf.VisitorGroup };
var raidWorker = new IncidentWorker_RaidEnemy { def = IncidentDefOf.RaidEnemy };

Lord CreateIncident(IncidentWorker worker, Faction receiver)
{
    ResetContext(receiver, owner);
    Lord created = null;
    Fixture.Incident = (_, parms) =>
    {
        Context(receiver);
        Check(parms.faction == null, "The receiver is captured before the NPC source is resolved.");
        parms.faction = npc;
        created = new Lord { faction = npc };
        map.lordManager.AddLord(created);
        created.SetJob();
        created.GotoToil();
        Check(created.faction == npc, "The incident Lord must retain the real NPC faction.");
    };
    Fixture.LordAction = (_, _) => Context(receiver);
    worker.TryExecute(new IncidentParms { target = map });
    Fixture.Incident = null;
    Fixture.LordAction = null;
    Restored(receiver, owner);
    return created;
}

CreateIncident(new IncidentWorker_TraderCaravanArrival { def = IncidentDefOf.TraderCaravanArrival }, resident);
var visitingLord = CreateIncident(visitorWorker, resident);
var raidingLord = CreateIncident(raidWorker, owner);
ResetContext();
foreach (var action in new Action[]
{
    visitingLord.LordTick, () => visitingLord.ReceiveMemo("TravelArrived"), visitingLord.Notify_SignalReceived,
    visitingLord.Notify_PawnDamaged, visitingLord.GotoToil, visitingLord.SetJob, visitingLord.Cleanup
})
{
    Fixture.LordAction = (lord, _) => { Context(resident); Check(lord.faction == npc, "Signals and transitions must retain the real NPC faction."); };
    action();
    Restored();
}

Fixture.LordAction = (lord, method) =>
{
    if (lord == raidingLord) { Context(owner); return; }
    Context(resident);
    raidingLord.LordTick();
    Context(resident);
};
visitingLord.LordTick();
Restored();
Fixture.LordAction = (_, _) => throw new InvalidOperationException("lord fixture");
try { visitingLord.ReceiveMemo("Leaving"); throw new Exception("Expected native callback failure"); }
catch (InvalidOperationException) { checks++; }
Restored();

var ceremonyLord = new Lord
{
    lordManager = map.lordManager, faction = npc,
    LordJob = new LordJob_BestowingCeremony { target = new Pawn { Faction = resident, Map = map } }
};
Fixture.LordAction = (_, _) => Context(resident);
ceremonyLord.ReceiveMemo("danger");
Restored();

var gathering = new Lord { lordManager = map.lordManager, faction = resident };
var ritual = new LordJob_Ritual { lord = gathering };
gathering.LordJob = ritual;
Faction completionRecipient = null;
Fixture.LordAction = (lord, method) =>
{
    Context(resident);
    if (method == nameof(Lord.LordTick)) ritual.ApplyOutcome();
    else completionRecipient = Faction.OfPlayer;
};
gathering.LordTick();
Check(completionRecipient == resident, "Anima completion uses the saved ritual faction even without an organizer pawn.");
Restored();
ritual.ApplyOutcome();
Restored();
Fixture.LordAction = (_, _) => throw new InvalidOperationException("ritual fixture");
try { ritual.ApplyOutcome(); throw new Exception("Expected outcome failure"); }
catch (InvalidOperationException) { checks++; }
Restored();
gathering.LordJob = new object();
Fixture.LordAction = (_, _) => Context(resident);
gathering.ReceiveMemo("depart");
gathering.Cleanup();
Restored();

// Even mismatched incoming world/map/global contexts must be restored exactly.
ResetContext(owner, spectator, visitor);
Fixture.LordAction = (_, _) => Context(resident);
visitingLord.LordTick();
Restored(owner, spectator, visitor);
ResetContext();

// Manager identity caches must be invalidated if live storage remaps a known
// manager. The global faction and the two actual manager selections are separate.
var oldOwnerMapData = map.multiplayer.factionData[owner.loadID];
var oldSpectatorMapData = map.multiplayer.factionData[spectator.loadID];
var oldOwnerWorldData = Mp.WorldComp.factionData[owner.loadID];
var oldVisitorWorldData = Mp.WorldComp.factionData[visitor.loadID];
map.multiplayer.factionData[owner.loadID] = oldSpectatorMapData;
map.multiplayer.factionData[spectator.loadID] = oldOwnerMapData;
Mp.WorldComp.factionData[owner.loadID] = oldVisitorWorldData;
Mp.WorldComp.factionData[visitor.loadID] = oldOwnerWorldData;
ResetContext(owner, spectator, visitor);
using (SharedMapIncidentContext.EnterLord(visitingLord)) Context(resident);
Restored(owner, spectator, visitor);
map.multiplayer.factionData[owner.loadID] = oldOwnerMapData;
map.multiplayer.factionData[spectator.loadID] = oldSpectatorMapData;
Mp.WorldComp.factionData[owner.loadID] = oldOwnerWorldData;
Mp.WorldComp.factionData[visitor.loadID] = oldVisitorWorldData;
ResetContext();

var pawn = new Pawn { Faction = npc, Map = map, lord = visitingLord };
visitingLord.ownedPawns.Add(pawn);
var jobs = new Pawn_JobTracker(pawn);
Fixture.LordAction = null;
Fixture.PawnAction = (p, method) =>
{
    Context(resident);
    Check(p.Faction == npc && p.lord.faction == npc, "NPC AI must not acquire the receiving faction as its real owner.");
    if (method == "TickInterval")
    {
        jobs.CheckForJobOverride();
        Context(resident);
    }
};
foreach (var action in new Action[] { pawn.Tick, () => pawn.TickInterval(1), pawn.TickRare, jobs.StartJob, jobs.EndCurrentJob,
    jobs.CheckForJobOverride, jobs.DetermineNextJob, jobs.DetermineNextConstantThinkTreeJob, jobs.JobTrackerTick, () => jobs.JobTrackerTickInterval(1) })
{
    action();
    Restored();
}
Fixture.PawnAction = (_, _) => throw new InvalidOperationException("job fixture");
try { jobs.EndCurrentJob(); throw new Exception("Expected job callback failure"); }
catch (InvalidOperationException) { checks++; }
Restored();

var opponentPawn = new Pawn { Faction = owner, Map = map };
Fixture.PawnAction = (p, _) =>
{
    if (p == opponentPawn)
    {
        Check(Faction.OfPlayer == owner, "A nested opposing colonist still executes in its own context.");
        Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "The opponent must not inherit the NPC's incident receiver.");
        return;
    }
    Context(resident);
    opponentPawn.Tick();
    Context(resident);
};
pawn.Tick();
Restored();
var untrackedPawn = new Pawn { Faction = npc, Map = map };
var otherTrackedPawn = new Pawn { Faction = npc, Map = map, lord = raidingLord };
Fixture.PawnAction = (p, _) =>
{
    if (p == untrackedPawn)
    {
        Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "A nested untracked NPC pawn cannot borrow a tracked pawn's receiving context.");
        return;
    }
    if (p == otherTrackedPawn) { Context(owner); return; }
    Context(resident);
    untrackedPawn.Tick();
    otherTrackedPawn.Tick();
    Context(resident);
};
pawn.Tick();
Restored();
var untrackedLord = new Lord { faction = npc, lordManager = map.lordManager };
Fixture.LordAction = (lord, _) =>
{
    if (lord == untrackedLord) Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "An unrelated Lord must not borrow another incident's receiver.");
    else { Context(resident); untrackedLord.LordTick(); Context(resident); }
};
visitingLord.LordTick();
Restored();
Fixture.PawnAction = (_, _) => Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Leaving a Lord ends incident NPC context.");
pawn.lord = null;
pawn.Tick();
Restored();
pawn.lord = visitingLord;
pawn.Faction = owner;
pawn.Tick();
Restored();
pawn.Faction = npc;
Fixture.PawnAction = null;
Fixture.LordAction = null;

// Creation is confined to the exact native incident, map and NPC source.
Lord unrelated = null;
var wrongMap = new Map { uniqueID = 9 };
wrongMap.lordManager = new LordManager(wrongMap);
Fixture.Incident = (_, parms) =>
{
    Context(resident);
    parms.faction = npc;
    unrelated = new Lord { faction = otherNpc };
    map.lordManager.AddLord(unrelated);
    Fixture.LordAction = (_, _) => Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Other NPC sources are not captured by the worker.");
    unrelated.LordTick();
    var wrongMapLord = new Lord { faction = npc };
    wrongMap.lordManager.AddLord(wrongMapLord);
    wrongMapLord.LordTick();
    Context(resident);
};
ResetContext(resident, owner);
visitorWorker.TryExecute(new IncidentParms { target = map });
Restored(resident, owner);
Fixture.Incident = (_, _) => Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "A different incident def remains untracked.");
new IncidentWorker_VisitorGroup { def = new IncidentDef() }.TryExecute(new IncidentParms { target = map });
Restored(resident, owner);
Fixture.Incident = (_, _) => { Context(resident); throw new InvalidOperationException("incident fixture"); };
try { visitorWorker.TryExecute(new IncidentParms { target = map }); throw new Exception("Expected incident callback failure"); }
catch (InvalidOperationException) { checks++; }
Restored(resident, owner);
Fixture.Incident = null;
Fixture.LordAction = null;
ResetContext();
Fixture.ThrowOnMapSet = true;
try { visitingLord.LordTick(); throw new Exception("Expected map setter failure"); }
catch (InvalidOperationException) { checks++; }
Restored();

var scope = SharedMapIncidentContext.EnterLord(visitingLord);
Context(resident);
scope.Dispose();
scope.Dispose();
Restored();

// Struct copies stay idempotent even after their pooled frame is reused.
var stale = scope;
var reused = SharedMapIncidentContext.EnterLord(visitingLord);
stale.Dispose();
Context(resident);
reused.Dispose();
Restored();
default(SharedMapIncidentContext.Scope).Dispose();

var outer = SharedMapIncidentContext.EnterLord(visitingLord);
var inner = SharedMapIncidentContext.EnterPawn(pawn);
try { outer.Dispose(); throw new Exception("Expected out-of-order disposal rejection"); }
catch (InvalidOperationException) { checks++; }
Context(resident);
inner.Dispose();
outer.Dispose();
Restored();

// A matching OfPlayer alone is insufficient: another native scope may have
// selected different managers while this Lord's execution remains on the stack.
using (SharedMapIncidentContext.EnterLord(visitingLord))
{
    map.multiplayer.SetFaction(spectator);
    Mp.WorldComp.SetFaction(visitor);
    using (SharedMapIncidentContext.EnterLord(visitingLord)) Context(resident);
    Check(Faction.OfPlayer == resident, "Nested manager selection preserves the incoming global faction.");
    Check(ReferenceEquals(map.designationManager, map.multiplayer.factionData[spectator.loadID].designationManager), "Nested execution restores its actual incoming map managers.");
    Check(ReferenceEquals(Current.Game.storyteller, Mp.WorldComp.factionData[visitor.loadID].storyteller), "Nested execution restores its independent incoming world managers.");
}
Restored();

Fixture.ThrowOnWorldSet = true;
try { SharedMapIncidentContext.EnterLord(visitingLord); throw new Exception("Expected world setter failure"); }
catch (InvalidOperationException) { checks++; }
Restored();
scope = SharedMapIncidentContext.EnterLord(visitingLord);
Fixture.ThrowOnMapSet = true;
try { scope.Dispose(); throw new Exception("Expected disposal setter failure"); }
catch (InvalidOperationException) { checks++; }
scope.Dispose();
Restored();

Fixture.PawnAction = null;
Fixture.LordAction = null;
using (SharedMapIncidentContext.EnterPawn(pawn))
{
    int reads = Find.World.startReads;
    int lookups = Find.FactionManager.lookups;
    jobs.JobTrackerTick();
    jobs.StartJob();
    visitingLord.ReceiveMemo("nested");
    Check(Find.World.startReads == reads && Find.FactionManager.lookups == lookups, "Same-Lord pawn/job/signal nesting must not rescan saved starts or resolve factions.");
    resident.defeated = true;
    using (SharedMapIncidentContext.EnterPawn(pawn))
        Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Defeated receivers must be suppressed even inside a warmed same-Lord execution.");
    resident.defeated = false;
    using (SharedMapIncidentContext.EnterLord(untrackedLord))
        Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "An untracked nested Lord still suppresses a warmed execution frame.");
    Context(resident);
}
Restored();

// Creation privileges do not survive an execution or suppression frame, even
// when both have the same receiving map/faction as their parent incident.
var executionCreated = new Lord { faction = npc };
var suppressedCreated = new Lord { faction = npc };
ResetContext(resident, owner);
var creationParms = new IncidentParms { target = map, faction = npc };
using (SharedMapIncidentContext.EnterIncident(visitorWorker, creationParms))
{
    using (SharedMapIncidentContext.Suppress())
        Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Nested quest signals cannot borrow the incident receiver.");
    Context(resident);
    using (SharedMapIncidentContext.EnterLord(visitingLord)) map.lordManager.AddLord(executionCreated);
    using (SharedMapIncidentContext.EnterLord(untrackedLord)) map.lordManager.AddLord(suppressedCreated);
    Context(resident);
}
using (SharedMapIncidentContext.EnterLord(executionCreated))
    Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Nested execution must never inherit its incident parent's capture privileges.");
using (SharedMapIncidentContext.EnterLord(suppressedCreated))
    Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Suppressed creation must remain untracked.");
Restored(resident, owner);
ResetContext();

long Allocated(Action action)
{
    for (int i = 0; i < 256; i++) action();
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 2048; i++) action();
    return GC.GetAllocatedBytesForCurrentThread() - before;
}
long directBytes = Allocated(() =>
{
    using var a = SharedMapIncidentContext.EnterPawn(pawn);
    using var b = SharedMapIncidentContext.EnterPawn(pawn);
    using var c = SharedMapIncidentContext.EnterLord(visitingLord);
    using var d = SharedMapIncidentContext.EnterLord(untrackedLord);
});
Check(directBytes == 0, $"Warmed outer/nested/suppression scopes must allocate no managed bytes; got {directBytes}.");
Fixture.PawnAction = (_, method) => { if (method == "Tick") jobs.JobTrackerTick(); };
long patchedBytes = Allocated(pawn.Tick);
Check(patchedBytes == 0, $"Warmed production Harmony Pawn.Tick -> JobTrackerTick must allocate no managed bytes; got {patchedBytes}.");
Fixture.PawnAction = null;
long lordBytes = Allocated(() => visitingLord.ReceiveMemo("nested"));
Check(lordBytes == 0, $"Warmed patched outer/nested Lord callbacks must allocate no managed bytes; got {lordBytes}.");
long incidentBytes = Allocated(() => SharedMapIncidentContext.EnterIncident(visitorWorker, creationParms).Dispose());
Check(incidentBytes == 0, $"Warmed incident creation scopes must allocate no managed bytes; got {incidentBytes}.");
Restored();
ResetContext(owner, spectator, visitor);
long mismatchedBytes = Allocated(() => SharedMapIncidentContext.EnterLord(visitingLord).Dispose());
Check(mismatchedBytes == 0, $"Warmed scopes with independent incoming map/world/global contexts must allocate no managed bytes; got {mismatchedBytes}.");
Restored(owner, spectator, visitor);
ResetContext();

// Recheck outer eligibility instead of caching residence across game mutations.
Find.World.starts.starts = [];
using (SharedMapIncidentContext.EnterPawn(pawn))
    Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "Removing residence must invalidate the next outer pawn entry.");
Find.World.starts.starts = starts;
using (SharedMapIncidentContext.EnterPawn(pawn)) Context(resident);
Restored();

// Round-trip the receiving and source references through all native scribe passes.
Scribe.mode = LoadSaveMode.Saving;
Scribe.node = [];
visitingLord.ExposeData();
Check(Scribe.node["mpSharedIncidentReceivingFaction"] == resident.loadID, "Save the receiving player faction, not the NPC source.");
Check(Scribe.node["faction"] == npc.loadID, "Native Lord.faction must still save the NPC source.");
var saved = Scribe.node;
var reloaded = new Lord { lordManager = map.lordManager };
owner = Player(10);
resident = Player(12);
npc = new Faction { loadID = 1 };
settlement.Faction = owner;
Find.FactionManager.factions = [owner, resident, visitor, spectator, npc, otherNpc];
ResetContext();
Scribe.mode = LoadSaveMode.LoadingVars;
reloaded.ExposeData();
Scribe.mode = LoadSaveMode.ResolvingCrossRefs;
reloaded.ExposeData();
Fixture.LordAction = (lord, _) =>
{
    Context(resident);
    Check(lord.faction == npc, "Reloading resolves the source and receiver independently by saved IDs.");
};
Scribe.mode = LoadSaveMode.PostLoadInit;
reloaded.ExposeData();
Scribe.mode = LoadSaveMode.Inactive;
Restored();
reloaded.LordTick();
Restored();
Fixture.LordAction = (_, _) => Check(SharedMapIncidentContext.ReceivingFaction(map) == null, "An older save without a receiving reference cannot invent one.");
Scribe.node = new Dictionary<string, int> { ["faction"] = npc.loadID };
var oldLord = new Lord { lordManager = map.lordManager };
foreach (var mode in new[] { LoadSaveMode.LoadingVars, LoadSaveMode.ResolvingCrossRefs, LoadSaveMode.PostLoadInit })
{
    Scribe.mode = mode;
    oldLord.ExposeData();
}
Scribe.mode = LoadSaveMode.Saving;
Scribe.node = [];
oldLord.ExposeData();
Check(!Scribe.node.ContainsKey("mpSharedIncidentReceivingFaction"), "Untracked Lords do not acquire a new save association.");
Scribe.mode = LoadSaveMode.Inactive;
oldLord.LordTick();
Restored();

Console.WriteLine($"Passed {checks} incident context checks (production scopes + Harmony, managed engine fixtures; not a live game).");
