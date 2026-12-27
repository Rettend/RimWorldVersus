using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

[HarmonyPatch(typeof(JobDriver), nameof(JobDriver.SetupToils))]
static class JobSetup
{
    internal sealed class Choices
    {
        internal int cleaning = -1;
        internal int roofs = -1;
        internal int roofMap = -1;
        internal int roofOwner = -1;
    }

    [ThreadStatic] internal static JobDriver current;
    static readonly ConditionalWeakTable<JobDriver, Choices> choices = new();

    internal static void Prefix(JobDriver __instance, out (JobDriver previous, bool pushed) __state)
    {
        __state = (current, false);
        current = __instance;
        if (Scribe.mode != LoadSaveMode.PostLoadInit || !PlayerRelations.Active ||
            __instance.pawn?.Faction is not { def.isPlayer: true } owner ||
            Find.FactionManager?.ofPlayer is not { } previous || owner == previous) return;

        // Map managers may still be loading. Only change the player context here.
        __state.pushed = true;
        FactionContext.Push(owner);
    }

    internal static void Finalizer((JobDriver previous, bool pushed) __state)
    {
        current = __state.previous;
        if (__state.pushed) FactionContext.Pop();
    }

    internal static bool Matches(Pawn pawn) => pawn != null && current?.pawn == pawn;
    internal static Choices For(JobDriver driver) => choices.GetOrCreateValue(driver);

    internal static void Remember(ref int saved, ref bool result)
    {
        if (saved < 0) saved = result ? 1 : 0;
        else result = saved == 1;
    }

    static void RoofOrigin(Choices saved)
    {
        if (saved.roofs != 1) return;
        Scribe_Values.Look(ref saved.roofMap, "mpRoofMap", -1);
        Scribe_Values.Look(ref saved.roofOwner, "mpRoofOwner", -1);
    }

    internal static void Expose(JobDriver driver)
    {
        if (Multiplayer.Client == null) return;
        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            int cleaning = -1, roofs = -1;
            Scribe_Values.Look(ref cleaning, "mpCleaningDisabled", -1);
            Scribe_Values.Look(ref roofs, "mpRoofCheck", -1);
            if (cleaning < 0 && roofs < 0) return;
            var loaded = For(driver);
            loaded.cleaning = cleaning;
            loaded.roofs = roofs;
            RoofOrigin(loaded);
        }
        else if (Scribe.mode == LoadSaveMode.Saving && choices.TryGetValue(driver, out var saved))
        {
            Scribe_Values.Look(ref saved.cleaning, "mpCleaningDisabled", -1);
            Scribe_Values.Look(ref saved.roofs, "mpRoofCheck", -1);
            RoofOrigin(saved);
        }
    }
}

[HarmonyPatch(typeof(JobDriver), nameof(JobDriver.ExposeData))]
static class JobSetupSave
{
    static void Prefix(JobDriver __instance) => JobSetup.Expose(__instance);
}
