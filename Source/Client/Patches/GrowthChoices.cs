using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(ChoiceLetter_GrowthMoment), nameof(ChoiceLetter_GrowthMoment.TrySetChoices))]
static class GrowthChoices
{
    internal static bool Ready(ChoiceLetter_GrowthMoment letter) =>
        (letter.passionChoiceCount <= 0 || letter.passionChoices != null) &&
        (letter.traitChoiceCount <= 0 || letter.traitChoices != null);

    internal static (List<SkillDef> passions, Trait trait) DefaultOptions(ChoiceLetter_GrowthMoment letter)
    {
        letter.TrySetChoices();
        using var random = Rand.Block(Gen.HashCombineInt(letter.pawn.thingIDNumber, letter.arrivalTick) ^ 0x562718);
        var passions = letter.passionChoices?.Where(s =>
            ChoiceLetter_GrowthMoment.IsValidGrowthPassionOption(letter.pawn, s, checkGenes: false)).InRandomOrder().Take(letter.passionGainsCount).ToList();
        var traits = letter.traitChoices?.Where(t => !letter.pawn.story.traits.HasTrait(t.def)).ToList();
        var trait = traits.NullOrEmpty() ? null : traits.RandomElement();
        return (passions, trait);
    }

    static bool Prefix(ChoiceLetter_GrowthMoment __instance, out bool __state)
    {
        __state = false;
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.InInterface || __instance.ArchiveView || Ready(__instance)) return false;
        Rand.PushState(Gen.HashCombineInt(__instance.pawn.thingIDNumber, __instance.arrivalTick));
        __state = true;
        return true;
    }

    static void Finalizer(bool __state)
    {
        if (__state) Rand.PopState();
    }
}