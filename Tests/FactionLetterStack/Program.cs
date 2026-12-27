using System.Xml.Linq;
using System.Xml;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Mp = Multiplayer.Client.Multiplayer;

int checks = 0;
void Check(bool value, string name)
{
    if (!value) throw new Exception(name);
    checks++;
}

var host = new Faction(10);
var guest = new Faction(12);
var spectator = new Faction(11);
foreach (var faction in new[] { host, guest, spectator })
{
    Find.FactionManager.factions.Add(faction.loadID, faction);
    Mp.WorldComp.factionData.Add(faction.loadID, new());
}
History DataHistory(Faction faction) => Mp.WorldComp.factionData[faction.loadID].history;
void Switch(Faction faction)
{
    Mp.RealPlayerFaction = Faction.OfPlayer = faction;
    Find.History = DataHistory(faction);
    FactionLetterStack.SetHistory(Find.History);
    FactionLetterStack.Restore();
}
void Receive(Faction faction, Letter letter, int delay = 0)
{
    var previous = (Faction.OfPlayer, Find.History);
    Faction.OfPlayer = faction;
    Find.History = DataHistory(faction);
    FactionLetterStack.SetHistory(Find.History);
    bool pushed = false;
    try
    {
        if (!FactionLetterStack.BeforeReceive(Find.LetterStack, letter, delay, ref pushed)) return;
        if (delay > 0)
            Find.LetterStack.letterQueue.Add(letter);
        else
        {
            Find.LetterStack.letters.Add(letter);
            Check(!FactionLetterStack.TryArchivedOnly(letter, out var archived) || !archived,
                "Native Archive.Add/Received must already see the newly inserted letter as pending.");
            Find.History.archive.letters.Add(letter);
            letter.received++;
        }
        FactionLetterStack.Received(Find.LetterStack, letter);
    }
    finally
    {
        if (pushed) FactionExtensions.PopFaction();
        (Faction.OfPlayer, Find.History) = previous;
        FactionLetterStack.SetHistory(Find.History);
    }
}
void Dismiss(Letter letter)
{
    Find.LetterStack.letters.Remove(letter);
    letter.removed++;
    FactionLetterStack.Removed(Find.LetterStack, letter);
}
XElement SaveHistory(History history)
{
    Scribe.node = new("history");
    Scribe.mode = LoadSaveMode.Saving;
    FactionLetterStack.ExposeHistory(history);
    Scribe.mode = LoadSaveMode.Inactive;
    return Scribe.node;
}
void LoadHistory(History history, XElement node)
{
    Scribe.node = node;
    var doc = new XmlDocument();
    doc.LoadXml(node.ToString());
    Scribe.loader.curXmlParent = doc.DocumentElement;
    foreach (var mode in new[] { LoadSaveMode.LoadingVars, LoadSaveMode.ResolvingCrossRefs, LoadSaveMode.PostLoadInit })
    {
        Scribe.mode = mode;
        FactionLetterStack.ExposeHistory(history);
    }
    Scribe.mode = LoadSaveMode.Inactive;
}

// Regression: the host's saved old stack must not appear when joining faction 12.
var visitor = new Letter(0);
var gift = new Letter(1) { read = true };
var tantrum = new Letter(2);
var oldDismissed = new Letter(3);
DataHistory(host).archive.letters.AddRange([visitor, gift, tantrum, oldDismissed]);
// Run the real load phases before the native stack is restored. A missing
// reference-list field resolves to [], which is not proof of saved dismissal.
LoadHistory(DataHistory(host), new XElement("history"));
LoadHistory(DataHistory(guest), new XElement("history"));
LoadHistory(DataHistory(spectator), new XElement("history"));
Find.LetterStack.letters.AddRange([visitor, gift, tantrum]);
Switch(guest);
Check(Find.LetterStack.letters.Count == 0, "Joining a legacy guest faction must not show the host's old letters.");
Check(DataHistory(host).archive.letters.Count == 4, "Joining must not remove native archive entries.");
Switch(host);
Check(Find.LetterStack.letters.SequenceEqual([visitor, gift, tantrum]), "The legacy host's proven pending stack must survive a switch.");
Check(gift.read && gift.received == 0 && gift.removed == 0, "Restoring must retain read state and not receive/remove letters again.");
Check(!Find.LetterStack.letters.Contains(oldDismissed), "Legacy archives must never be replayed.");

var local = new Letter(-25);
Receive(host, local);
Receive(host, local, 100);
Check(!Find.LetterStack.letters.Contains(local) && !Find.LetterStack.letterQueue.Contains(local) &&
    !Find.History.archive.Contains(local), "Local letters never enter authoritative collections.");
Find.LetterStack.letters.AddRange([local, new Letter(49)]);
Find.LetterStack.letterQueue.Add(local);
FactionLetterStack.PrepareSave(Find.LetterStack);
Check(Find.LetterStack.letters.SequenceEqual([visitor, gift, tantrum]) && Find.LetterStack.letterQueue.Count == 0,
    "The native save cannot reference local or unarchived letters.");
Mp.WorldComp.spectatorFaction = spectator;
foreach (var viewer in new[] { guest, host })
{
    Switch(viewer);
    FactionExtensions.PushFaction(null, spectator, true);
    var notices = new List<int>();
    FactionLetterStack.DeliverGlobal(() =>
    {
        var faction = Faction.OfPlayer;
        Check(Find.History == DataHistory(faction), "Season notice receiver and archive must match.");
        notices.Add(faction.loadID);
    });
    Check(notices.SequenceEqual([10, 12]) && Faction.OfPlayer == spectator && Find.History == DataHistory(spectator),
        "Season notices select each colony once in ID order, then restore spectator simulation.");
    FactionExtensions.PopFaction();
    Check(Faction.OfPlayer == viewer && Find.History == DataHistory(viewer), "World tick restores the local viewer.");
}
var publicHost = new Letter(20);
var publicGuest = new Letter(21);
FactionLetterStack.Deliver([guest, host], null, () =>
    Receive(Faction.OfPlayer, Faction.OfPlayer == guest ? publicGuest : publicHost));
Check(publicHost.received == 1 && publicGuest.received == 1, "Each player receives one relation announcement.");
Check(!Find.LetterStack.letters.Contains(publicGuest), "Temporary guest simulation must not leak its stack into host presentation.");
Check(FactionLetterStack.TryArchivedOnly(publicGuest, out var guestArchived) && !guestArchived,
    "Hidden pending letters must not become archive-cullable.");
FactionExtensions.PushFaction(null, guest, true);
Check(Find.LetterStack.LettersListForReading.SequenceEqual([publicGuest]), "Guest simulation on the host reads only guest letters.");
FactionExtensions.PopFaction();
Check(Find.LetterStack.LettersListForReading.SequenceEqual([visitor, gift, tantrum, publicHost]), "Popping the simulation restores host letters.");
Dismiss(publicHost);
Switch(guest);
Check(Find.LetterStack.letters.SequenceEqual([publicGuest]), "The guest must get its exact independent public-notification copy.");
Check(publicGuest.ID == 21 && publicGuest.received == 1, "Restoring must not allocate IDs or notify again.");
Dismiss(publicGuest);
Switch(host);
Check(!Find.LetterStack.letters.Contains(publicHost), "Host dismissal must survive a switch.");
Switch(guest);
Check(Find.LetterStack.letters.Count == 0, "Guest dismissal must survive a switch.");
Check(DataHistory(host).archive.Contains(publicHost) && DataHistory(guest).archive.Contains(publicGuest),
    "Independent dismissals must leave both native archived copies intact.");

var automatic = new Letter(30) { read = true, arrivalTick = 500 };
FactionLetterStack.Deliver([guest, host], guest, () => Receive(Faction.OfPlayer, automatic));
Check(!DataHistory(host).archive.Contains(automatic) && automatic.received == 1, "Only the offer recipient receives the letter.");
var restore = FactionLetterStack.Snapshot(DataHistory(guest));
var rolledBack = new Letter(31);
FactionLetterStack.Deliver([host, guest], guest, () => Receive(Faction.OfPlayer, rolledBack));
restore();
Check(!DataHistory(guest).archive.Contains(rolledBack) && Find.LetterStack.letters.SequenceEqual([automatic]),
    "Rollback restores both the live letter list and the native archive.");
var guestSave = SaveHistory(DataHistory(guest));
Check(guestSave.Element("mpPendingLetters")!.Elements("li").Single().Value == "Letter_30",
    "Pending save entries must use native Letter_ IDs and reference look mode.");
var hostSave = SaveHistory(DataHistory(host));
Check(hostSave.Element("mpPendingLetters")!.Elements("li").Select(l => l.Value)
    .SequenceEqual(["Letter_0", "Letter_1", "Letter_2"]),
    "Saving a foreign history must preserve its pending letters and exclude its dismissed copy.");
var loadedAutomatic = new Letter(30) { read = true, arrivalTick = 500 };
Scribe.references = new[] { visitor, gift, tantrum, loadedAutomatic }.ToDictionary(l => l.GetUniqueLoadID());
var loadedGuestHistory = new History();
loadedGuestHistory.archive.letters.Add(loadedAutomatic);
LoadHistory(loadedGuestHistory, guestSave);
Mp.WorldComp.factionData[guest.loadID].history = loadedGuestHistory;
// Simulate receiving a host snapshot's native stack during join/reload.
Find.LetterStack.letters = [visitor, gift, tantrum];
Switch(guest);
Check(ReferenceEquals(Find.LetterStack.letters.Single(), loadedAutomatic), "Load must resolve the native archive object, not clone or re-receive it.");
Check(loadedAutomatic.read && loadedAutomatic.arrivalTick == 500 && loadedAutomatic.received == 0,
    "Automatic/read/arrival data must stay native and untouched on load.");
var emptyGuestSave = new XElement("history", new XElement("mpPendingLetters"));
LoadHistory(loadedGuestHistory, emptyGuestSave);
Switch(guest);
Check(Find.LetterStack.letters.Count == 0, "An explicitly empty saved pending list must not import stale host stack entries.");

// A delayed guest letter is deep-saved by the native global queue, not History.
var delayed = new Letter(40) { arrivalTick = 800 };
Receive(guest, delayed, delay: 50);
Check(!Find.LetterStack.letters.Contains(delayed) && !DataHistory(guest).archive.Contains(delayed),
    "A delayed letter must remain queued rather than being restored early.");
Scribe.node = new("li");
Scribe.mode = LoadSaveMode.Saving;
FactionLetterStack.ExposeLetter(delayed);
var delayedSave = Scribe.node;
Check((int)delayedSave.Element("mpLetterFaction")! == guest.loadID, "The deep-saved queue letter must retain its recipient.");
var loadedDelayed = new Letter(40) { arrivalTick = 800 };
Scribe.mode = LoadSaveMode.LoadingVars;
FactionLetterStack.ExposeLetter(loadedDelayed);
Scribe.mode = LoadSaveMode.Inactive;
Find.LetterStack.letterQueue = [loadedDelayed];
Switch(host);
Receive(spectator, loadedDelayed); // World ticks run in spectator context.
Find.LetterStack.letterQueue.Remove(loadedDelayed);
Check(DataHistory(guest).archive.Contains(loadedDelayed) && !DataHistory(spectator).archive.Contains(loadedDelayed),
    "Delayed delivery must archive under its original recipient, not the temporary world faction.");
Check(Faction.OfPlayer == host && Find.History == DataHistory(host) && FactionExtensions.contexts.Count == 0,
    "Delayed delivery must restore every temporary faction context.");
Check(!Find.LetterStack.letters.Contains(loadedDelayed), "Delayed foreign delivery must stay out of the host stack.");
Switch(guest);
Check(ReferenceEquals(Find.LetterStack.letters.Single(), loadedDelayed), "The delayed letter must be restored exactly once after delivery.");
Check(loadedDelayed.received == 1 && loadedDelayed.removed == 0, "Restoring queued letters must not repeat native receipt side effects.");
Check(FactionLetterStack.Recipient(loadedDelayed) == guest, "A loaded letter keeps its recipient for shortcuts.");
var clock = new Map(5);
Find.Maps.Add(clock);
Mp.MapContext = clock;
var timed = new LetterWithTimeout(50);
timed.StartTimeout(100);
LetterClock.Postfix(timed);
var moving = new LetterWithTimeout(51) { disappearAtTick = 220 };
Find.TickManager.worldTicks = 120;
clock.mapTicks = 700;
LetterClock.Bind(moving, clock);
Check(moving.disappearAtTick == 800 && LetterClock.Source(moving) == clock, "Moving to the held map clock preserves remaining ticks.");
LetterClock.Bind(moving, null);
Check(moving.disappearAtTick == 220 && LetterClock.Source(moving) == null, "A world session uses the world clock.");
clock.mapTicks = Find.TickManager.worldTicks = 0;
Scribe.node = new("li");
Scribe.mode = LoadSaveMode.Saving;
LetterClock.Expose(timed);
var restored = new LetterWithTimeout(50) { disappearAtTick = timed.disappearAtTick };
Scribe.mode = LoadSaveMode.LoadingVars;
LetterClock.Expose(restored);
Scribe.mode = LoadSaveMode.Inactive;
Receive(guest, restored);
Switch(host);
Mp.MapContext = null;
Find.TickManager.ticksGameInt = 500;
FactionLetterTick.Tick(null);
Check(restored.defaults == 0 && restored.removed == 0, "World time cannot expire a saved map deadline.");
Mp.MapContext = clock;
Find.TickManager.ticksGameInt = clock.mapTicks = 75;
FactionLetterTick.Tick(clock);
Check(restored.defaults == 0, "A slower map still has time to choose.");
Find.TickManager.ticksGameInt = clock.mapTicks = 110;
FactionLetterTick.Tick(clock);
FactionLetterTick.Tick(clock);
Check(restored.defaults == 1 && restored.removed == 1, "An overdue choice is applied and removed once.");
Check(Faction.OfPlayer == host && FactionExtensions.contexts.Count == 0, "Map expiry restores the previous faction.");
Console.WriteLine($"Passed {checks} pending-letter restoration checks.");
