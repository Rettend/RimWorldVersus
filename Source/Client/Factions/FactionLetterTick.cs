using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Patches;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.RemoveLetter))]
static class FactionLetterDismiss
{
    static bool Prefix(LetterStack __instance, Letter let)
    {
        if (!FactionLetterStack.Active || !Multiplayer.InInterface)
            return true;
        if (Multiplayer.ShouldSync && !IsDrawingGrowthMomentDialog.isDrawing && __instance.letters.Contains(let))
            Dismiss(let.ID);
        return false;
    }

    public static void Dismiss(int id)
    {
        var stack = Find.LetterStack;
        if (Multiplayer.ExecutingCmds && FactionLetterStack.Active && stack.letters.Find(l => l.ID == id) is { } letter)
            stack.RemoveLetter(letter);
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.LetterStackUpdate))]
static class FactionLetterHighlight
{
    static bool Prefix(LetterStack __instance)
    {
        if (!FactionLetterStack.Active)
            return true;

        int index = __instance.mouseoverLetterIndex;
        __instance.mouseoverLetterIndex = -1;
        if (index >= 0 && index < __instance.letters.Count)
            __instance.letters[index].lookTargets.TryHighlight();
        return false;
    }
}

[HarmonyPatch(typeof(LetterWithTimeout), nameof(LetterWithTimeout.StartTimeout))]
static class LetterClock
{
    sealed class Clock { internal int mapId = -1; }
    static readonly ConditionalWeakTable<LetterWithTimeout, Clock> clocks = new();

    internal static void Postfix(LetterWithTimeout __instance)
    {
        if (FactionLetterStack.Active && Multiplayer.GameComp.asyncTime)
            clocks.GetOrCreateValue(__instance).mapId = Multiplayer.MapContext?.uniqueID ?? -1;
    }

    internal static Map Source(LetterWithTimeout letter) =>
        clocks.TryGetValue(letter, out var clock) && clock.mapId >= 0 ? Find.Maps.GetById(clock.mapId) : null;

    internal static int Now(Map map) => map?.AsyncTime()?.mapTicks ?? Multiplayer.AsyncWorldTime.worldTicks;

    internal static void Bind(LetterWithTimeout letter, Map map)
    {
        if (!FactionLetterStack.Active || !Multiplayer.GameComp.asyncTime || !letter.TimeoutActive) return;
        var source = Source(letter);
        if (source == map) return;
        letter.disappearAtTick += Now(map) - Now(source);
        clocks.GetOrCreateValue(letter).mapId = map?.uniqueID ?? -1;
    }

    internal static void Expose(LetterWithTimeout letter)
    {
        if (Multiplayer.game == null) return;
        int id = clocks.TryGetValue(letter, out var clock) ? clock.mapId : -1;
        Scribe_Values.Look(ref id, "mpTimeoutMap", -1);
        if (Scribe.mode == LoadSaveMode.LoadingVars && id >= 0)
            clocks.GetOrCreateValue(letter).mapId = id;
    }
}

[HarmonyPatch(typeof(LetterWithTimeout), nameof(LetterWithTimeout.ExposeData))]
static class SaveLetterClock
{
    static void Postfix(LetterWithTimeout __instance) => LetterClock.Expose(__instance);
}

[HarmonyPatch]
static class ReadLetterClock
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(LetterWithTimeout), nameof(LetterWithTimeout.TimeoutPassed));
        yield return AccessTools.PropertyGetter(typeof(LetterWithTimeout), nameof(LetterWithTimeout.LastTickBeforeTimeout));
        yield return AccessTools.Method(typeof(LetterWithTimeout), nameof(LetterWithTimeout.PostProcessedLabel));
    }

    static void Prefix(LetterWithTimeout __instance, ref int? __state)
    {
        if (!__instance.TimeoutActive || !FactionLetterStack.Active || !Multiplayer.GameComp.asyncTime) return;
        var source = LetterClock.Source(__instance);
        if (source == Multiplayer.MapContext && !Multiplayer.InInterface) return;
        __state = Find.TickManager.ticksGameInt;
        Find.TickManager.ticksGameInt = LetterClock.Now(source);
    }

    static void Finalizer(int? __state)
    {
        if (__state.HasValue) Find.TickManager.ticksGameInt = __state.Value;
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.LetterStackTick))]
static class FactionLetterTick
{
    static void Postfix() => Tick(null);

    internal static void Tick(Map map)
    {
        if (!FactionLetterStack.Active || map != null && !Multiplayer.GameComp.asyncTime)
            return;

        int tick = Find.TickManager.TicksGame;
        foreach (var pair in Multiplayer.WorldComp.factionData)
        {
            if (map != null && !FactionLetterStack.HasTimeout(pair.Value.history, map)) continue;
            var faction = Find.FactionManager.GetById(pair.Key);
            if (faction == null)
                continue;
            map.PushFaction(faction, force: true);
            try
            {
                var stack = Find.LetterStack;
                var letters = stack.letters;
                for (int i = letters.Count - 1; i >= 0; i--)
                {
                    if (i >= letters.Count)
                        continue;
                    var letter = letters[i];
                    var timed = letter as LetterWithTimeout;
                    var source = timed?.TimeoutActive == true && Multiplayer.GameComp.asyncTime ? LetterClock.Source(timed) : null;
                    if (source != map) continue;
                    bool due = timed?.TimeoutActive == true && timed.disappearAtTick <= tick + 1;
                    if (due && timed.disappearAtTick <= tick)
                    {
                        // Test other reasons for expiry (e.g. a dead pawn) independently of the overdue clock.
                        int deadline = timed.disappearAtTick;
                        timed.disappearAtTick = tick + 1;
                        try { Resolve(stack, timed); }
                        finally { timed.disappearAtTick = deadline; }
                    }
                    else if (!letter.CanShowInLetterStack)
                        stack.RemoveLetter(letter);
                    else if (due && CloseDialogsForExpiredLetters.ApplyDefault(timed) && letters.Contains(letter))
                        stack.RemoveLetter(letter);
                }
            }
            finally { map.PopFaction(); }
        }
    }

    static void Resolve(LetterStack stack, LetterWithTimeout letter)
    {
        if (letter.CanShowInLetterStack)
            CloseDialogsForExpiredLetters.ApplyDefault(letter);
        if (stack.letters.Contains(letter))
            stack.RemoveLetter(letter);
    }
}
