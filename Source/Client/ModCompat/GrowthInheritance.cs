using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Multiplayer.Client.Patches;
using RimWorld.Planet;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class GrowthInheritance
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(GrowthInheritance));
        plan.Add("Growth_Moments_Make_Sense_Now.HarmonyPatches", "GMMSN_TrySetChoices",
            "static Boolean(ChoiceLetter_GrowthMoment,Int32&,Int32&)", nameof(UseVanilla));
        plan.Native(typeof(ChoiceLetter_GrowthMoment), "TrySetChoices", nameof(Begin), nameof(Inherit));
        return plan;
    }

    // Fill vanilla slots first: the mod's retry loops can run forever with too few valid choices.
    private static bool UseVanilla(ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = true;
        return false;
    }

    private static void Begin(ChoiceLetter_GrowthMoment __instance, out bool __state) =>
        __state = Multiplayer.Client != null && !Multiplayer.InInterface && !__instance.ArchiveView &&
            !__instance.choiceMade && !GrowthChoices.Ready(__instance);

    private static void Inherit(ChoiceLetter_GrowthMoment __instance, bool __state)
    {
        if (!__state || __instance.pawn.DestroyedOrNull()) return;
        var child = __instance.pawn;
        using var random = Rand.Block(Gen.HashCombineInt(child.thingIDNumber, __instance.arrivalTick) ^ 0x474d);
        var skills = new List<SkillDef>();
        var traits = new List<Trait>();
        foreach (var parent in child.relations.DirectRelations.Where(r => r.def == PawnRelationDefOf.Parent)
                     .Select(r => r.otherPawn).OrderBy(p => p.thingIDNumber))
        {
            if (parent.Dead || !parent.IsFreeColonist || parent.Faction != child.Faction ||
                !(child.MapHeld != null && child.MapHeld == parent.MapHeld || child.GetCaravan()?.ContainsPawn(parent) == true)) continue;
            foreach (var skill in parent.skills.skills)
                if (skill.passion > child.skills.GetSkill(skill.def).passion && Rand.Chance(0.25f) &&
                    ChoiceLetter_GrowthMoment.IsValidGrowthPassionOption(child, skill.def, false) && !skills.Contains(skill.def))
                    skills.Add(skill.def);
            foreach (var trait in parent.story.traits.allTraits)
                if (!trait.Suppressed && trait.sourceGene == null && trait.def != TraitDefOf.Gay &&
                    trait.def != TraitDefOf.Bisexual && trait.def != TraitDefOf.Asexual &&
                    !child.story.traits.HasTrait(trait.def) && Rand.Chance(0.25f) && traits.All(t => t.def != trait.def))
                    traits.Add(new Trait(trait.def, trait.Degree));
        }

        if (__instance.passionChoices is { } passions)
            __instance.passionChoices = skills.Concat(passions).Distinct().Take(passions.Count).ToList();
        if (__instance.traitChoices is { } choices)
            __instance.traitChoices = traits.Concat(choices.Where(t => traits.All(i => i.def != t.def))).Take(choices.Count).ToList();
    }
}
