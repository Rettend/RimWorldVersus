using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// History owns the native, deep-saved letters. Keep only references here so a
// dismissed letter stays archived and restoring the stack never receives it again.
static class FactionLetterStack
{
    sealed class Pending
    {
        public List<Letter> letters;
        public bool hasSavedLetters;
    }

    sealed class Receiver
    {
        public int factionId = -1;
        public Pending pending;
    }

    static readonly ConditionalWeakTable<History, Pending> histories = new();
    static readonly ConditionalWeakTable<Letter, Receiver> receivers = new();

    internal static bool Active => Multiplayer.Client != null && Multiplayer.game != null && Multiplayer.GameComp?.multifaction == true;

    internal static Faction Recipient(Letter letter) =>
        receivers.TryGetValue(letter, out var saved) && saved.factionId >= 0
            ? Find.FactionManager.GetById(saved.factionId) : null;

    static Pending ForHistory(History history)
    {
        var pending = histories.GetValue(history, _ => new Pending());
        if (pending.letters == null)
        {
            // Older saves have no pending metadata. Only the native stack proves
            // that a letter was pending; never resurrect the rest of an archive.
            pending.letters = new List<Letter>();
            foreach (var letter in Find.LetterStack.LettersListForReading)
                if (letter is { ID: >= 0 } && history.archive.Contains(letter))
                    pending.letters.Add(letter);
            Track(pending);
        }
        return pending;
    }

    static void Track(Pending pending)
    {
        foreach (var letter in pending.letters)
            receivers.GetValue(letter, _ => new Receiver()).pending = pending;
    }

    internal static void ExposeHistory(History history)
    {
        if (Multiplayer.game == null)
            return;

        var pending = Scribe.mode == LoadSaveMode.Saving
            ? ForHistory(history)
            : histories.GetValue(history, _ => new Pending());

        if (Scribe.mode == LoadSaveMode.LoadingVars)
            pending.hasSavedLetters = Scribe.loader.curXmlParent["mpPendingLetters"] != null;

        // Native TakeResolvedRefList turns a missing field into [], losing the
        // distinction between a legacy save and an explicitly empty stack.
        // Skip absent metadata in every load phase; migrate after native refs
        // have finished resolving, from the proven native stack only.
        if (Scribe.mode != LoadSaveMode.Saving && !pending.hasSavedLetters)
            return;

        if (Scribe.mode == LoadSaveMode.Saving)
            Prune(pending.letters, history);
        Scribe_Collections.Look(ref pending.letters, "mpPendingLetters", LookMode.Reference);
        if (Scribe.mode == LoadSaveMode.PostLoadInit && pending.letters != null)
        {
            Prune(pending.letters, history);
            Track(pending);
        }
    }

    internal static void ExposeLetter(Letter letter)
    {
        if (Multiplayer.game == null)
            return;

        var receiver = receivers.GetValue(letter, _ => new Receiver());
        // The queue is deep-saved by LetterStack, before delivery adds the letter
        // to its recipient's archive. Retain the recipient across that boundary.
        Scribe_Values.Look(ref receiver.factionId, "mpLetterFaction", -1);
    }

    internal static void SetHistory(History history)
    {
        if (!Active || history == null || Scribe.mode != LoadSaveMode.Inactive)
            return;

        if (!histories.TryGetValue(history, out var pending) || pending.letters == null)
        {
            // ChangeRealPlayerFaction switches history before its restore postfix.
            foreach (var data in Multiplayer.WorldComp.factionData.Values)
                ForHistory(data.history);
            pending = ForHistory(history);
        }
        Find.LetterStack.letters = pending.letters;
    }

    internal static void DeliverGlobal(System.Action receive) =>
        Deliver(Find.FactionManager.AllFactions.Where(PlayerRelations.Participating), null, receive);

    internal static void Deliver(IEnumerable<Faction> players, Faction recipient, System.Action receive)
    {
        foreach (var faction in players.Where(f => recipient == null || f == recipient).OrderBy(f => f.loadID))
        {
            FactionExtensions.PushFaction(null, faction, force: true);
            try { receive(); }
            finally { FactionExtensions.PopFaction(); }
        }
    }

    internal static System.Action Snapshot(History history)
    {
        var letters = ForHistory(history).letters;
        var archive = history.archive.ArchivablesListForReading;
        var pendingBefore = letters.ToArray();
        var archiveBefore = archive.ToArray();
        return () =>
        {
            letters.Clear();
            letters.AddRange(pendingBefore);
            archive.Clear();
            archive.AddRange(archiveBefore);
        };
    }

    static void Prune(List<Letter> letters, History history) =>
        letters.RemoveAll(letter => letter == null || letter.ID < 0 || !history.archive.Contains(letter));

    internal static void PrepareSave(LetterStack stack)
    {
        if (Multiplayer.Client == null || Multiplayer.game == null) return;
        Prune(stack.letters, Find.History);
        stack.letterQueue.RemoveAll(letter => letter == null || letter.ID < 0);
    }

    internal static bool BeforeReceive(LetterStack stack, Letter letter, int delayTicks, ref bool pushed)
    {
        if (Multiplayer.Client != null && letter.ID < 0) return false;
        if (!Active) return true;

        if (delayTicks <= 0 && stack.letterQueue.Contains(letter) &&
            receivers.TryGetValue(letter, out var queued) && queued.factionId >= 0 &&
            Find.FactionManager.GetById(queued.factionId) is { } faction)
        {
            FactionExtensions.PushFaction(null, faction, force: true);
            pushed = true;
        }

        var receiver = receivers.GetValue(letter, _ => new Receiver());
        receiver.factionId = Faction.OfPlayer.loadID;
        receiver.pending = ForHistory(Find.History);
        return true;
    }

    internal static void Received(LetterStack stack, Letter letter)
    {
        if (!Active || letter.ID < 0 || !stack.LettersListForReading.Contains(letter))
            return;

        var pending = ForHistory(Find.History);
        if (!pending.letters.Contains(letter))
            pending.letters.Add(letter);
        receivers.GetValue(letter, _ => new Receiver()).pending = pending;
    }

    internal static void Removed(LetterStack stack, Letter letter)
    {
        if (Active && !stack.LettersListForReading.Contains(letter) &&
            receivers.TryGetValue(letter, out var receiver))
            receiver.pending?.letters.Remove(letter);
    }

    internal static bool TryArchivedOnly(Letter letter, out bool archived)
    {
        archived = false;
        if (!Active || !receivers.TryGetValue(letter, out var receiver) || receiver.pending?.letters == null)
            return false;
        // ReceiveLetter calls Archive.Add and Received before our postfix. Its
        // just-added native entry must already count as pending during those calls.
        archived = !receiver.pending.letters.Contains(letter) &&
            !Find.LetterStack.LettersListForReading.Contains(letter);
        return true;
    }

    internal static bool HasTimeout(History history, Map map)
    {
        foreach (var letter in ForHistory(history).letters)
            if (letter is LetterWithTimeout { TimeoutActive: true } timed && LetterClock.Source(timed) == map)
                return true;
        return false;
    }

    internal static void Restore()
    {
        if (!Active)
            return;

        SetHistory(Find.History);
        Find.LetterStack.mouseoverLetterIndex = -1;
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ExposeData))]
static class SavePendingLetters
{
    static void Prefix(LetterStack __instance)
    {
        if (Scribe.mode == LoadSaveMode.Saving)
            FactionLetterStack.PrepareSave(__instance);
    }
}

[HarmonyPatch(typeof(History), nameof(History.ExposeData))]
static class FactionLetterHistoryExpose
{
    static void Postfix(History __instance) => FactionLetterStack.ExposeHistory(__instance);
}

[HarmonyPatch(typeof(Letter), nameof(Letter.ExposeData))]
static class FactionLetterExpose
{
    static void Postfix(Letter __instance) => FactionLetterStack.ExposeLetter(__instance);
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.RemoveLetter))]
static class FactionLetterRemove
{
    static void Postfix(LetterStack __instance, Letter let) => FactionLetterStack.Removed(__instance, let);
}

[HarmonyPatch]
static class FactionLetterArchivedOnly
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(Letter), nameof(Letter.ArchivedOnly));
        yield return AccessTools.Method(typeof(Letter), "RimWorld.IArchivable.get_CanCullArchivedNow");
    }

    static bool Prefix(Letter __instance, ref bool __result)
    {
        if (!FactionLetterStack.TryArchivedOnly(__instance, out var archived))
            return true;
        __result = archived;
        return false;
    }
}

[HarmonyPatch(typeof(MultiplayerGame), nameof(MultiplayerGame.ChangeRealPlayerFaction), typeof(Faction), typeof(bool))]
static class FactionLetterRestore
{
    static void Postfix() => FactionLetterStack.Restore();
}
