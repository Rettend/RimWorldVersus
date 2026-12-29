using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

sealed class ColonyPreview : GameInitData
{
    internal ColonyKitDef kit;
}

static class KitPawns
{
    internal static ColonyKitDef CurrentKit
    {
        get
        {
            var init = Current.Game?.InitData;
            var kit = init is ColonyPreview preview ? preview.kit : ColonyKits.Of(init?.playerFaction);
            return kit is { Open: false } ? kit : null;
        }
    }

    internal static PawnGenerationRequest Request(KitFounder role)
    {
        var faction = Faction.OfPlayer;
        return new PawnGenerationRequest(faction.def.basicMemberKind, faction, PawnGenerationContext.PlayerStarter,
            forceGenerateNewPawn: true, canGeneratePawnRelations: false, allowAddictions: false, forbidAnyTitle: true,
            fixedIdeo: faction.ideos.PrimaryIdeo, forcedXenotype: role.xenotype ?? XenotypeDefOf.Baseliner,
            forcedXenogenes: role.xenotype == null ? role.xenogenes : null, forceNoGear: true,
            biologicalAgeRange: new FloatRange(20f, 50f), validatorPreGear: new Candidate(role).Accept)
        {
            ForceNoIdeoGear = true
        };
    }

    // PawnGenerator retries failed validators and discards the rejected pawns.
    sealed class Candidate(KitFounder role)
    {
        internal bool Tribal => role.tribalChildhood;

        internal bool Accept(Pawn pawn) =>
            pawn.DevelopmentalStage.Adult() &&
            pawn.health.hediffSet.hediffs.All(h => h is Hediff_ChemicalDependency) &&
            MeditationFocusTypeAvailabilityCache.PawnCanUse(pawn, MeditationFocusDefOf.Natural) == Tribal &&
            role.skills.All(s => !pawn.skills.GetSkill(s.skill).TotallyDisabled);
    }

    [HarmonyPatch(typeof(PawnBioAndNameGenerator), nameof(PawnBioAndNameGenerator.GiveAppropriateBioAndNameTo))]
    static class Childhood
    {
        static void Prefix(PawnGenerationRequest request, ref FactionDef factionType)
        {
            if (request.ValidatorPreGear?.Target is Candidate { Tribal: true })
                factionType = FactionDefOf.PlayerTribe;
        }
    }

    internal static void Dress(Pawn pawn, KitFounder role)
    {
        foreach (var item in role.wear)
            pawn.apparel.Wear((Apparel)ColonyKits.Make(item), dropReplacedApparel: false);
    }

    [HarmonyPatch(typeof(StartingPawnUtility), nameof(StartingPawnUtility.NewGeneratedStartingPawn))]
    static class Roll
    {
        static void Postfix(int index, Pawn __result)
        {
            if (index < 0 || CurrentKit is not { } kit) return;
            var role = kit.founders[index];
            var pawn = __result;
            if (role.xenotype == null)
                pawn.genes.xenotypeName = $"{kit.label} {role.label}";
            if (role.implant is { } recipe)
                pawn.health.AddHediff(recipe.addsHediff, recipe.Worker.GetPartsToApplyOn(pawn, recipe).First());
            Dress(pawn, role);
            foreach (var requirement in role.skills)
            {
                var skill = pawn.skills.GetSkill(requirement.skill);
                skill.levelInt = KitRules.BaseLevel(skill.levelInt, skill.Aptitude, requirement.minLevel);
            }
            var first = pawn.skills.GetSkill(role.skills[0].skill);
            if (first.passion == Passion.None) first.passion = Passion.Minor;
        }
    }

    static bool Healthy(Pawn pawn, KitFounder role)
    {
        var conditions = pawn.health.hediffSet.hediffs;
        Hediff implant = null;
        if (role.implant is { } recipe)
        {
            implant = conditions.Find(h => h.def == recipe.addsHediff &&
                MedicalRecipesUtility.GetFixedPartsToApplyOn(recipe, pawn).Contains(h.Part));
            if (implant == null) return false;
        }
        // Added hands replace the fingers on that hand.
        return conditions.All(h => h == implant || h is Hediff_ChemicalDependency { LinkedGene: not null } ||
            implant is Hediff_AddedPart && h is Hediff_MissingPart && h.Part?.parent == implant.Part);
    }

    internal static void Validate(ColonyKitDef kit, List<Pawn> pawns)
    {
        if (kit is not { Open: false }) return;
        if (pawns.Count != 3 || pawns.Count != kit.founders.Count)
            throw new InvalidOperationException("Unexpected founder count.");
        for (int i = 0; i < pawns.Count; i++)
        {
            var pawn = pawns[i];
            var role = kit.founders[i];
            var type = role.xenotype ?? XenotypeDefOf.Baseliner;
            var inherited = type.inheritable ? type.genes : new List<GeneDef>();
            var added = role.xenotype == null || type.inheritable ? role.xenogenes : type.genes;
            var endogenes = pawn.genes.Endogenes.Select(g => g.def).Where(g =>
                inherited.Contains(g) || g.endogeneCategory is not (EndogeneCategory.HairColor or EndogeneCategory.Melanin));
            if (pawn.genes.Xenotype != type || !KitRules.SameGenes(pawn.genes.Xenogenes.Select(g => g.def), added) ||
                !KitRules.SameGenes(endogenes, inherited) || !pawn.DevelopmentalStage.Adult() ||
                !role.skills.All(s => s.PawnSatisfies(pawn)) || pawn.skills.GetSkill(role.skills[0].skill).passion == Passion.None ||
                MeditationFocusTypeAvailabilityCache.PawnCanUse(pawn, MeditationFocusDefOf.Natural) != role.tribalChildhood ||
                !Healthy(pawn, role))
                throw new InvalidOperationException($"Starting pawn does not match {role.label}.");
        }
    }

    [HarmonyPatch(typeof(Page_ConfigureStartingPawns), nameof(Page_ConfigureStartingPawns.DrawPawnList))]
    static class Slots
    {
        static bool Prefix(Page_ConfigureStartingPawns __instance, Rect rect)
        {
            if (CurrentKit is not { } kit) return true;
            var pawns = Find.GameInitData.startingAndOptionalPawns;
            for (int i = 0; i < kit.founders.Count; i++)
            {
                var row = new Rect(rect.x, rect.y + 64f * i, rect.width, 62f).ContractedBy(3f);
                Widgets.DrawOptionBackground(row, __instance.curPawnIndex == i);
                var text = row.ContractedBy(4f);
                Widgets.Label(text.TopHalf(), kit.founders[i].label);
                using (new TextBlock(Color.gray))
                    Widgets.Label(text.BottomHalf(), pawns[i].LabelShort.Truncate(text.width));
                if (Widgets.ButtonInvisible(row)) __instance.curPawnIndex = i;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Page_ConfigureStartingPawns), nameof(Page_ConfigureStartingPawns.DrawXenotypeEditorButton))]
    static class HideEditor
    {
        static bool Prefix() => CurrentKit == null;
    }

    [HarmonyPatch(typeof(CharacterCardUtility), nameof(CharacterCardUtility.LifestageAndXenotypeOptions))]
    static class HideXenotypeOptions
    {
        static bool Prefix() => CurrentKit == null;
    }
}
