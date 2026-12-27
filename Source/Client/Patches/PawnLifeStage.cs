using HarmonyLib;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.ExposeData))]
static class LoadedLifeStage
{
    internal static void Postfix(Pawn_AgeTracker __instance)
    {
        if (Multiplayer.Client == null || Scribe.mode != LoadSaveMode.PostLoadInit) return;

        // A cache miss after loading is not a birthday. Keep pending changes on living pawns.
        if (__instance.pawn.health?.Dead == true) __instance.lifeStageChange = false;
        if (__instance.cachedLifeStageIndex < 0)
            __instance.cachedLifeStageIndex = Index(__instance);
    }

    static int Index(Pawn_AgeTracker tracker)
    {
        if (tracker.lockedLifeStageIndex >= 0) return tracker.lockedLifeStageIndex;
        if (tracker.growth < 0f) tracker.CalculateInitialGrowth();

        var race = tracker.pawn.RaceProps;
        var ages = race.lifeStageAges;
        float age = race.Humanlike ? tracker.AgeBiologicalYears : Mathf.Lerp(0f, ages[ages.Count - 1].minAge, tracker.growth);
        for (int i = ages.Count - 1; i > 0; i--)
            if (ages[i].minAge <= age + 1E-06f) return i;
        return 0;
    }
}

[HarmonyPatch(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.RecalculateLifeStageIndex))]
static class DeadPawnLifeStage
{
    static void Postfix(Pawn_AgeTracker __instance)
    {
        if (Multiplayer.Client != null && __instance.pawn.health?.Dead == true)
            __instance.lifeStageChange = false;
    }
}