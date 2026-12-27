using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Mp = Multiplayer.Client.Multiplayer;

// Linked production UI code with managed fixtures, not a running game or real
// Harmony patch application. Membership is supplied by the fixture below.
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

void NextFrame() { Time.frameCount++; SharedSettlementPresentation.Refresh(); }
SharedSettlementAppearance Appearance(Settlement settlement)
{
    SharedSettlementPresentation.TryGet(settlement, out var appearance);
    return appearance;
}

var owner = new Faction { loadID = 10, Name = "Owner" };
var resident = new Faction { loadID = 20, Name = "Resident" };
var visitor = new Faction { loadID = 30, Name = "Visitor" };
var spectator = new Faction { loadID = 11, Name = "Spectator" };
var npc = new Faction { loadID = 40, IsPlayer = false };
Find.FactionManager.AllFactionsListForReading.AddRange([visitor, npc, resident, spectator, owner]);
Mp.WorldComp.spectatorFaction = spectator;
Mp.RealPlayerFaction = owner;
Faction.OfPlayer = owner;
Mp.Ticking = true;
var console = new Thing { Faction = resident };
Check(SharedBattlefieldNotificationsShortCircuit.Receiver(console) == resident, "Short circuits go to the building owner.");
foreach (var name in new[] { "VisitorGroup", "TraderCaravanArrival", "OrbitalTraderArrival", "ShortCircuit" })
    Check(!SharedBattlefieldNotifications.IsPublicIncident(new IncidentDef { defName = name }),
        $"{name} must not forward a private notification.");
Check(SharedBattlefieldNotifications.IsPublicIncident(new IncidentDef { defName = "RaidEnemy", workerClass = typeof(IncidentWorker_RaidEnemy) }),
    "An enemy raid remains public.");
foreach (var (name, type) in new[] {
    ("WastepackInfestation", typeof(IncidentWorker_WastepackInfestation)),
    ("ToxicFallout", typeof(IncidentWorker_MakeGameCondition)),
    ("OrbitalDebris", typeof(IncidentWorker_OrbitalDebris)),
    ("ChimeraAssault", typeof(IncidentWorker_ChimeraAssault)) })
{
    Check(SharedBattlefieldNotifications.IsPublicIncident(new IncidentDef { defName = name, workerClass = type }),
        $"Broadcast {name} across the affected map.");
    Check(!SharedBattlefieldNotifications.IsPublicIncident(new IncidentDef { defName = name, workerClass = typeof(IncidentWorker) }),
        $"A different worker cannot make {name} public by name alone.");
}
Mp.Ticking = false;
Check(SharedBattlefieldNotificationsShortCircuit.Receiver(console) == owner, "Outside simulation keep native routing.");
var settlement = new Settlement { Faction = owner };
var map = new Map { uniqueID = 1, Parent = settlement };
var pawn = new Pawn { Faction = visitor };
map.mapPawns.spawned.Add(pawn);
Find.Maps.Add(map);
var starts = Find.World.starts.starts;
starts.Add(new SharedMapFactionStart { factionId = resident.loadID, mapId = map.uniqueID });

NextFrame();
var appearance = Appearance(settlement);
Check(appearance?.Matches([owner, resident, visitor]) == true, "Settlement segments use faction IDs, not manager order.");
Check(Find.World.renderer.Changes == 1, "A newly shared settlement invalidates the static mesh.");
var originalPlayer = Faction.OfPlayer;
Faction.OfPlayer = resident;
var factions = appearance.FactionLine;
var neutral = factions + "\nNeutral (0)";
Check(SharedSettlementPresentation.InspectString(settlement, neutral) == factions, "Shared settlements omit the owner's relation.");
owner.PlayerRelationKind = "Ally";
owner.PlayerGoodwill = 70;
Check(SharedSettlementPresentation.InspectString(settlement, factions + "\nCooldown\nAlly (+70)\nTrade") ==
    factions + "\nCooldown\nTrade", "Only the relation line is removed.");
owner.Hidden = true;
Check(SharedSettlementPresentation.InspectString(settlement, factions + "\nAlly") == factions, "Hidden goodwill has no suffix.");
owner.Hidden = false;
owner.PlayerRelationKind = "Neutral";
owner.PlayerGoodwill = 0;
Faction.OfPlayer = owner;
Check(SharedSettlementPresentation.InspectString(settlement, factions + "\nSettled: today") == factions + "\nSettled: today",
    "The owner retains the native settlement date.");
Faction.OfPlayer = originalPlayer;
for (int i = 0; i < 30; i++) NextFrame();
long before = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 1000; i++) NextFrame();
long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
Check(allocated == 0, $"Unchanged settlement frames must reuse scratch storage (allocated {allocated} bytes).");
Check(ReferenceEquals(Appearance(settlement), appearance) && Find.World.renderer.Changes == 1,
    "Unchanged frames preserve the appearance and static mesh.");

var sourceTexture = new Texture2D(2, 1, TextureFormat.RGBA32, false);
var material = appearance.GetMaterial(new Material { mainTexture = sourceTexture });
var icon = appearance.GetIcon(sourceTexture);
resident.Color = new Color(0, 1, 0);
NextFrame();
Check(!ReferenceEquals(Appearance(settlement), appearance), "A faction color change replaces the appearance while paused.");
Check(material.Destroyed && material.mainTexture.Destroyed && icon.Destroyed, "Replaced appearances dispose their generated resources.");

pawn.Faction = owner;
NextFrame();
Check(Appearance(settlement)?.Matches([owner, resident]) == true, "A visiting pawn's faction change removes its old participant.");
pawn.Faction = visitor;
NextFrame();
Check(Appearance(settlement)?.Matches([owner, resident, visitor]) == true, "Visitor membership is rechecked without a tick change.");
map.mapPawns.spawned.Clear();
NextFrame();
Check(Appearance(settlement)?.Matches([owner, resident]) == true, "A visitor leaving the map updates the icon.");
resident.defeated = true;
NextFrame();
Check(Appearance(settlement) == null, "A defeated faction no longer shares the icon.");
resident.defeated = false;
NextFrame();
Check(Appearance(settlement) != null, "Restoring a faction rechecks its saved start.");
starts.Clear();
NextFrame();
Check(Appearance(settlement) == null, "Removing a saved start removes a resident without pawns.");
Faction.OfPlayer = resident;
Check(SharedSettlementPresentation.InspectString(settlement, neutral) == neutral, "A single faction's relation stays visible.");
Faction.OfPlayer = originalPlayer;
starts.Add(new SharedMapFactionStart { factionId = resident.loadID, mapId = map.uniqueID });
NextFrame();
Check(Appearance(settlement) != null, "Adding a saved start updates the icon.");
Mp.RealPlayerFaction = spectator;
Faction.OfPlayer = visitor;
NextFrame();
Check(Appearance(settlement)?.Matches([owner, resident]) == true, "Local and command faction identity do not change segment ordering.");
Find.Maps.Clear();
NextFrame();
Check(Appearance(settlement) == null, "Unloading a map removes its shared appearance.");
Find.Maps.Add(map);
NextFrame();
Check(Appearance(settlement) != null, "Loading a map restores its shared appearance.");
resident.IsPlayer = false;
NextFrame();
Check(Appearance(settlement) == null, "A faction losing player status leaves the cached faction order.");
resident.IsPlayer = true;
NextFrame();
Find.FactionManager.AllFactionsListForReading.Remove(resident);
NextFrame();
Check(Appearance(settlement) == null, "Removing a faction from the manager invalidates the cached faction order.");
Find.FactionManager.AllFactionsListForReading.Insert(0, resident);
NextFrame();
Check(Appearance(settlement)?.Matches([owner, resident]) == true, "Re-added factions are inserted by ID, not manager order.");
settlement.Faction = npc;
NextFrame();
Check(Appearance(settlement) == null, "NPC settlement ownership disables the shared presentation.");
settlement.Faction = owner;
NextFrame();
Mp.GameComp.multifaction = false;
NextFrame();
Check(Appearance(settlement) == null, "Disabling multifaction removes generated appearances.");
Mp.GameComp.multifaction = true;
NextFrame();
var oldAppearance = Appearance(settlement);
Find.World = new World();
SharedSettlementPresentation.Refresh();
Check(Appearance(settlement) == null && oldAppearance != null, "World replacement invalidates even in the same UI frame.");
Find.World.starts.starts.Add(new SharedMapFactionStart { factionId = resident.loadID, mapId = map.uniqueID });

var ownBlueprint = new Blueprint_Build { Faction = owner };
var opponentBlueprint = new Blueprint_Build { Faction = resident };
var neutralBlueprint = new Blueprint_Build();
var opponentBuilding = new Thing { Faction = resident };
var selection = new List<object> { ownBlueprint, opponentBlueprint, neutralBlueprint, opponentBuilding, new object() };
Faction.OfPlayer = owner;
Mp.RealPlayerFaction = resident;
Check(ReferenceEquals(OpponentBlueprints.EditableSelectedObject(ownBlueprint), ownBlueprint), "Command-owned blueprints remain editable.");
Check(OpponentBlueprints.EditableSelectedObject(opponentBlueprint) == null, "Opponent blueprints are skipped inside the native loop.");
Check(ReferenceEquals(OpponentBlueprints.EditableSelectedObject(neutralBlueprint), neutralBlueprint), "Factionless blueprints retain native handling.");
Check(ReferenceEquals(OpponentBlueprints.EditableSelectedObject(opponentBuilding), opponentBuilding), "Non-blueprint storage objects retain native handling.");
Faction.OfPlayer = resident;
Check(OpponentBlueprints.EditableSelectedObject(ownBlueprint) == null &&
    ReferenceEquals(OpponentBlueprints.EditableSelectedObject(opponentBlueprint), opponentBlueprint),
    "A synchronized command immediately uses its own faction, not UI identity or a frame cache.");
Check(selection.Count == 5 && selection[1] == opponentBlueprint, "Filtering does not change the actual selection.");
for (int i = 0; i < 30; i++) OpponentBlueprints.EditableSelectedObject(ownBlueprint);
before = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 1000; i++)
    foreach (var selectedObject in selection)
        OpponentBlueprints.EditableSelectedObject(selectedObject);
allocated = GC.GetAllocatedBytesForCurrentThread() - before;
Check(allocated == 0, $"Repeated native selection filtering must not allocate (allocated {allocated} bytes).");
Mp.Client = null;
Check(ReferenceEquals(OpponentBlueprints.EditableSelectedObject(ownBlueprint), ownBlueprint), "Single-player selection is untouched.");
Mp.Client = new object();

var current = AccessTools.PropertyGetter(typeof(List<object>.Enumerator), nameof(List<object>.Enumerator.Current));
var original = new CodeInstruction(OpCodes.Call, current);
var selectedObjects = new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Selector), nameof(Selector.SelectedObjects)));
var transpiler = typeof(OpponentBlueprintSelectedEditsPatch).GetMethod("Transpiler", BindingFlags.NonPublic | BindingFlags.Static);
var patched = ((IEnumerable<CodeInstruction>)transpiler.Invoke(null, [new[] { selectedObjects, original }])).ToArray();
Check(patched.Length == 3 && ReferenceEquals(patched[0], selectedObjects) && ReferenceEquals(patched[1], original) &&
    patched[2].Calls(AccessTools.Method(typeof(OpponentBlueprints), nameof(OpponentBlueprints.EditableSelectedObject))),
    "The transpiler filters the current item without replacing or copying SelectedObjects.");
bool rejectedChangedLoop = false;
try
{
    ((IEnumerable<CodeInstruction>)transpiler.Invoke(null, [Array.Empty<CodeInstruction>()])).ToArray();
}
catch (InvalidOperationException) { rejectedChangedLoop = true; }
Check(rejectedChangedLoop, "Unexpected native loop changes cannot silently disable opponent filtering.");

Mp.RealPlayerFaction = owner;
Faction.OfPlayer = owner;
foreach (var faction in Find.FactionManager.AllFactionsListForReading)
{
    Mp.WorldComp.factionData[faction.loadID] = new object();
    map.component.factionData[faction.loadID] = new MapFactionData();
}
var firePostfix = typeof(SharedBattlefieldNotificationsFireAlert).GetMethod("Postfix", BindingFlags.NonPublic | BindingFlags.Static);
var checkFireAlert = (FireAlertPostfix)firePostfix.CreateDelegate(typeof(FireAlertPostfix));
SharedMapFactionArrival.MembershipChecks = 0;
Fire alert = null;
checkFireAlert(ref alert);
Check(SharedMapFactionArrival.MembershipChecks == 0, "A fire-free map does not discover or sort participants.");
for (int i = 0; i < 30; i++) checkFireAlert(ref alert);
before = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 1000; i++) checkFireAlert(ref alert);
allocated = GC.GetAllocatedBytesForCurrentThread() - before;
Check(allocated == 0, $"Fire-free alert polling must not allocate (allocated {allocated} bytes).");
var fire = new Fire { Position = 7 };
map.listerThings.fires.Add(fire);
map.component.factionData[resident.loadID].areaManager.Home.cells.Add(7);
object[] result = [null];
firePostfix.Invoke(null, result);
Check(ReferenceEquals(result[0], fire), "A visible fire in another participant's home area extends the existing alert.");
map.Fogged.Add(7);
result[0] = null;
firePostfix.Invoke(null, result);
Check(result[0] == null, "Fogged fires remain hidden.");
map.Fogged.Clear();
Check(SharedBattlefieldNotifications.Participants(map).SequenceEqual([owner, resident]), "Letter participants retain deterministic faction-ID order.");
map.mapPawns.spawned.Add(pawn);
Mp.RealPlayerFaction = spectator;
Check(SharedBattlefieldNotifications.Participants(map).SequenceEqual([owner, resident, visitor]),
    "Simulation participation reads live membership within the same UI frame and ignores local faction identity.");
Find.Maps.Clear();
Check(SharedBattlefieldNotifications.Participants(map).Length == 0, "Unloaded maps cannot forward letters to stale participants.");
SharedSettlementPresentation.Clear();
Console.WriteLine($"Passed {checks} shared UI performance checks (managed fixtures, not a live game).");

delegate void FireAlertPostfix(ref Fire result);
