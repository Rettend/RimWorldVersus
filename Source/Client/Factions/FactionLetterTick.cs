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

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.LetterStackTick))]
static class FactionLetterTick
{
    static void Postfix(LetterStack __instance)
    {
        if (!FactionLetterStack.Active)
            return;

        int tick = Find.TickManager.TicksGame;
        foreach (var pair in Multiplayer.WorldComp.factionData)
        {
            var faction = Find.FactionManager.GetById(pair.Key);
            if (faction == null)
                continue;
            FactionExtensions.PushFaction(null, faction, force: true);
            try
            {
                var letters = __instance.letters;
                for (int i = letters.Count - 1; i >= 0; i--)
                {
                    if (i >= letters.Count)
                        continue;
                    var letter = letters[i];
                    if (!letter.CanShowInLetterStack)
                        __instance.RemoveLetter(letter);
                    else if (letter is LetterWithTimeout timed && timed.disappearAtTick == tick + 1)
                        CloseDialogsForExpiredLetters.ApplyDefault(timed);
                }
            }
            finally { FactionExtensions.PopFaction(); }
        }
    }
}
