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
    private static Func<ModSettings> options;
    private static FieldInfo passionChance, traitChance, opinion, genes;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(GrowthInheritance));
        const string root = "Growth_Moments_Make_Sense_Now.";
        var type = assembly.GetType(root + "GMMSNSettings", true);
        FieldInfo Field(string name) => type.GetField(name) ?? throw new MissingFieldException(name);
        passionChance = Field("inheritPassionChance");
        traitChance = Field("inheritTraitChance");
        opinion = Field("opinionOfParentsMatter");
        genes = Field("childrenInheritGeneTraits");
        options = PawnSettings.Register("mpGrowth", type, root + "GrowthMomentsMakeSenseNowMod");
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

    // PawnGenerator.GenerateTraitsFor has no public predicate for a particular degree.
    private static bool Eligible(Pawn pawn, Trait source)
    {
        var def = source.def;
        var story = pawn.story;
        if (def.GetGenderSpecificCommonality(pawn.gender) <= 0 ||
            ModsConfig.BiotechActive && (def == TraitDefOf.Gay || def == TraitDefOf.Bisexual || def == TraitDefOf.Asexual) ||
            story.traits.HasTrait(def) || story.traits.allTraits.Any(t => def.ConflictsWith(t)) ||
            def.requiredWorkTypes != null && pawn.OneOfWorkTypesIsDisabled(def.requiredWorkTypes) ||
            pawn.WorkTagIsDisabled(def.requiredWorkTags) ||
            pawn.workSettings != null && def.forcedPassions?.Any(s =>
                s.IsDisabled(story.DisabledWorkTagsBackstoryTraitsAndGenes, pawn.GetDisabledWorkTypes(true))) == true ||
            story.Childhood?.DisallowsTrait(def, source.Degree) == true ||
            story.Adulthood?.DisallowsTrait(def, source.Degree) == true) return false;
        var candidate = new Trait(def, source.Degree);
        if (pawn.kindDef.disallowedTraitsWithDegree?.Any(t => t.Matches(candidate)) == true) return false;
        return pawn.mindState?.mentalBreaker is not { } breaker ||
            (breaker.BreakThresholdMinor + candidate.OffsetOfStat(StatDefOf.MentalBreakThreshold)) *
            candidate.MultiplierOfStat(StatDefOf.MentalBreakThreshold) <= 0.5f;
    }

    private static void Inherit(ChoiceLetter_GrowthMoment __instance, bool __state)
    {
        if (!__state || __instance.pawn.DestroyedOrNull()) return;
        var child = __instance.pawn;
        using var random = Rand.Block(Gen.HashCombineInt(child.thingIDNumber, __instance.arrivalTick) ^ 0x474d);
        var settings = options();
        var skills = new List<SkillDef>();
        var traits = new List<Trait>();
        foreach (var parent in child.relations.DirectRelations.Where(r => r.def == PawnRelationDefOf.Parent)
                     .Select(r => r.otherPawn).OrderBy(p => p.thingIDNumber))
        {
            if (parent.Dead || parent.HostFaction != null || !RecacheColonistBelieverCountPatch.IsColonistAnyFaction(parent) || parent.Faction != child.Faction ||
                !(child.MapHeld != null && child.MapHeld == parent.MapHeld || child.GetCaravan()?.ContainsPawn(parent) == true)) continue;
            float weight = (bool)opinion.GetValue(settings) ? Math.Max(0f, 1 + child.relations.OpinionOf(parent) / 100f) : 1f;
            foreach (var skill in parent.skills.skills)
                if (skill.passion > child.skills.GetSkill(skill.def).passion && Rand.Chance(weight * (float)passionChance.GetValue(settings)) &&
                    ChoiceLetter_GrowthMoment.IsValidGrowthPassionOption(child, skill.def, false) && !skills.Contains(skill.def))
                    skills.Add(skill.def);
            foreach (var trait in parent.story.traits.allTraits)
                if (!trait.Suppressed && (trait.sourceGene == null || (bool)genes.GetValue(settings)) &&
                    Eligible(child, trait) && Rand.Chance(weight * (float)traitChance.GetValue(settings)) && traits.All(t => t.def != trait.def))
                    traits.Add(new Trait(trait.def, trait.Degree));
        }

        if (__instance.passionChoices is { } passions)
            __instance.passionChoices = skills.Concat(passions).Distinct().Take(passions.Count).ToList();
        if (__instance.traitChoices is { } choices)
            __instance.traitChoices = traits.Concat(choices.Where(t => traits.All(i => i.def != t.def))).Take(choices.Count).ToList();
    }
}
