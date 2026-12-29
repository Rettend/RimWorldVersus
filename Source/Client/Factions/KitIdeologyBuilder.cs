using System;
using System.Linq;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

public static class KitIdeologyBuilder
{
    // The caller assigns the new ideology to the faction and registers it with IdeoManager.
    public static Ideo Create(ColonyKitDef kit, FactionDef faction)
    {
        var spec = kit.ideology;
        if (!ModsConfig.IdeologyActive || spec.structure.category != MemeCategory.Structure ||
            spec.meme.category != MemeCategory.Normal || !IdeoFoundation.MemeCountRangeFluidAbsolute.Includes(1) ||
            !IdeoUtility.IsMemeAllowedForInitialFluidIdeo(spec.meme) ||
            !IdeoUtility.IsMemeAllowedFor(spec.structure, faction) || !IdeoUtility.IsMemeAllowedFor(spec.meme, faction) ||
            spec.structure.exclusionTags.Any(spec.meme.exclusionTags.Contains))
            throw new InvalidOperationException($"Invalid fluid start for {kit.defName}");

        var ideo = IdeoGenerator.MakeIdeo(DefDatabase<IdeoFoundationDef>.AllDefs.First(d =>
            d.foundationClass == typeof(IdeoFoundation_Deity)));
        var foundation = (IdeoFoundation_Deity)ideo.foundation;
        ideo.Fluid = true;
        ideo.initialPlayerIdeo = true;
        foundation.RandomizeCulture(new IdeoGenerationParms(faction, forNewFluidIdeo: true));
        foundation.RandomizePlace();
        ideo.memes.Add(spec.structure);
        ideo.memes.Add(spec.meme);
        ideo.SortMemesInDisplayOrder();
        foundation.GenerateDeities();
        foundation.GenerateTextSymbols();
        foundation.GenerateLeaderTitle();
        ideo.name = spec.name;
        ideo.MakeMemeberNamePluralDirty();
        ideo.thingStyleCategories.Add(new ThingStyleCategoryWithPriority(spec.style, 3));
        ideo.SortStyleCategories();
        ideo.style.ResetStylesForThingDef();
        // RandomizeIcon defers the random choice until the long event finishes.
        ideo.SetIcon(IdeoFoundation.GetRandomIconDef(ideo), IdeoFoundation.GetRandomColorDef(ideo));

        bool Allowed(PreceptDef def) => foundation.CanAddForFaction(def, faction, null, checkDuplicates: true);
        Precept Add(PreceptDef def, RitualPatternDef pattern = null)
        {
            if (ideo.GetPrecept(def) is { } existing) return existing;
            if (!Allowed(def)) throw new InvalidOperationException($"{kit.defName} cannot use {def.defName}");
            var precept = PreceptMaker.MakePrecept(def);
            ideo.AddPrecept(precept, true, faction, pattern ?? def.ritualPatternBase);
            return precept;
        }

        foreach (var def in spec.precepts) Add(def);
        Add(DefDatabase<PreceptDef>.GetNamed("Research_Normal"));
        var diversity = DefDatabase<PreceptDef>.GetNamed("IdeoDiversity_Standard");
        if (!ideo.HasMaxPreceptsForIssue(diversity.issue)) Add(diversity);

        foreach (var meme in ideo.memes)
            if (meme.requireOne != null)
                foreach (var group in meme.requireOne)
                    if (!group.Any(ideo.HasPrecept))
                        Add(group.Where(Allowed).OrderByDescending(d => d.defaultSelectionWeight).First());

        var defs = DefDatabase<PreceptDef>.AllDefsListForReading;
        foreach (var issue in DefDatabase<IssueDef>.AllDefsListForReading)
        {
            if (issue.allowMultiplePrecepts || ideo.HasMaxPreceptsForIssue(issue)) continue;
            var choice = defs.Where(d => d.issue == issue && d.defaultSelectionWeight > 0 && d.visible &&
                !typeof(Precept_ThingDef).IsAssignableFrom(d.preceptClass) &&
                !typeof(Precept_Role).IsAssignableFrom(d.preceptClass) && d.ritualPatternBase == null && Allowed(d))
                .OrderByDescending(d => d.defaultSelectionWeight).FirstOrDefault();
            if (choice != null) Add(choice);
        }

        foreach (var def in new[] { PreceptDefOf.IdeoRole_Leader, PreceptDefOf.IdeoRole_Moralist })
        {
            var role = (Precept_Role)Add(def);
            role.ApparelRequirements = null;
            role.restrictToSupremeGender = false;
        }
        Add(DefDatabase<PreceptDef>.GetNamed("IdeoRitualSeat"));
        Add(PreceptDefOf.Funeral);
        Add(PreceptDefOf.FuneralNoCorpse);
        foreach (var def in defs)
            if (def.ritualPatternBase != null && !def.countsTowardsPreceptLimit && def.canGenerateAsSpecialPrecept &&
                def.preceptInstanceCountCurve == null && Allowed(def))
                Add(def);

        var festival = (Precept_Ritual)Add(spec.ritual, spec.ritualPattern);
        festival.isAnytime = false;
        var date = festival.obligationTriggers.OfType<RitualObligationTrigger_Date>().Single();
        date.triggerDaysSinceStartOfYear = ((int)(GenTicks.TicksAbs / GenDate.TicksPerDay) + 15) % 60;
        festival.name = spec.ritualName;
        festival.nameLocked = true;
        if (!spec.reward.CanAttachToRitual(festival))
            throw new InvalidOperationException($"{kit.defName} cannot use {spec.reward.defName}");
        festival.attachableOutcomeEffect = spec.reward;
        festival.generatedAttachedReward = true;
        festival.ClearTipCache();

        foreach (var ritual in ideo.GetAllPreceptsOfType<Precept_Ritual>().ToList())
            if (ritual.behavior.def.preceptRequirements is { } requirements)
                foreach (var requirement in requirements)
                    if (!requirement.Met(ideo.PreceptsListForReading))
                        ideo.AddPrecept(requirement.MakePrecept(ideo), true, faction);

        var relic = (Precept_Relic)Add(PreceptDefOf.IdeoRelic);
        relic.ThingDef = spec.relic;
        relic.SetRandomStuff();
        relic.name = spec.relicName;
        relic.nameLocked = true;
        relic.ClearTipCache();
        ideo.RecachePrecepts();
        ideo.RegenerateDescription(force: true);
        return ideo;
    }
}
