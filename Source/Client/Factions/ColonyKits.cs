using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

public class ColonyKitHistory(World world) : WorldComponent(world)
{
    internal Dictionary<int, ColonyKitDef> kits = new();

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref kits, "versusColonyKits", LookMode.Value, LookMode.Def);
        kits ??= new();
    }
}

public static partial class ColonyKits
{
    internal static bool Supported(Scenario scenario) => scenario.AllParts.Any(p => p is ScenPart_ColonyKit);

    // The seven kits need every expansion they use, so there may be nothing to choose from.
    internal static bool Choosable(Scenario scenario) => Supported(scenario) && All.Any(k => !k.Open);

    public static ColonyKitDef Of(Faction faction) =>
        faction != null && Find.World.GetComponent<ColonyKitHistory>().kits.TryGetValue(faction.loadID, out var kit) ? kit : null;

    internal static void Set(Faction faction, ColonyKitDef kit)
    {
        var kits = Find.World.GetComponent<ColonyKitHistory>().kits;
        if (kit == null) kits.Remove(faction.loadID);
        else kits[faction.loadID] = kit;
    }

    internal static Ideo AssignIdeology(Faction faction, ColonyKitDef kit)
    {
        var ideology = KitIdeologyBuilder.Create(kit, faction.def);
        faction.ideos.SetPrimary(ideology);
        Find.IdeoManager.Add(ideology);
        return ideology;
    }

    internal static Thing Make(KitThing item)
    {
        var thing = ThingMaker.MakeThing(item.thing, item.stuff);
        thing.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Outsider);
        if (thing is Genepack pack) pack.Initialize(item.genes);
        if (thing.def.ingestible?.IsMeal == true)
            FoodUtility.GenerateGoodIngredients(thing, Faction.OfPlayer.ideos.PrimaryIdeo);
        return thing.def.Minifiable ? thing.MakeMinified() : thing;
    }

    internal static void Titles(ColonyKitDef kit, List<Pawn> pawns)
    {
        if (kit is not { Open: false } || Faction.OfEmpire is not { } empire) return;
        for (int i = 0; i < kit.founders.Count; i++)
        {
            var founder = kit.founders[i];
            if (founder.title == null) continue;
            var royalty = pawns[i].royalty;
            royalty.SetTitle(empire, founder.title, grantRewards: false, sendLetter: false);
            royalty.SetFavor(empire, founder.unspentHonor, notifyOnFavorChanged: false);
        }
    }

    [HarmonyPatch(typeof(ResearchUtility), nameof(ResearchUtility.ApplyPlayerStartingResearch))]
    static class StartingResearch
    {
        static bool Prefix()
        {
            if (Of(Faction.OfPlayer) is not { Open: false } kit) return true;
            var manager = Find.ResearchManager;
            // FinishProject recursively grants prerequisites, including projects traded away.
            manager.progress.Clear();
            foreach (var project in kit.research)
                manager.progress[project] = project.baseCost;
            manager.ReapplyAllMods();
            return false;
        }
    }
}

public class ScenPart_ColonyKit : ScenPart_ConfigPage_ConfigureStartingPawns
{
    public override void PostIdeoChosen()
    {
        int choices = pawnChoiceCount;
        if (KitPawns.CurrentKit != null) pawnChoiceCount = pawnCount;
        try { base.PostIdeoChosen(); }
        finally { pawnChoiceCount = choices; }
    }

    public override void GenerateStartingPawns()
    {
        if (KitPawns.CurrentKit is not { } kit)
        {
            base.GenerateStartingPawns();
            return;
        }
        StartingPawnUtility.ClearAllStartingPawns();
        for (int i = 0; i < kit.founders.Count; i++)
        {
            StartingPawnUtility.SetGenerationRequest(i, KitPawns.Request(kit.founders[i]));
            StartingPawnUtility.AddNewPawn(i);
        }
    }

    public override IEnumerable<Thing> PlayerStartingThings()
    {
        var faction = Faction.OfPlayer;
        var kit = ColonyKits.Of(faction) ?? ColonyKits.All.First(k => k.Open);
        foreach (var item in kit.supplies)
        {
            for (int remaining = item.count; remaining > 0;)
            {
                var thing = ColonyKits.Make(item);
                thing.stackCount = System.Math.Min(remaining, thing.def.stackLimit);
                remaining -= thing.stackCount;
                yield return thing;
            }
        }

        foreach (var animal in kit.animals)
        {
            float age = animal.newborn ? 0f : animal.age;
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(animal.kind, faction,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false, fixedGender: animal.gender,
                fixedBiologicalAge: age, fixedChronologicalAge: age,
                developmentalStages: animal.newborn ? DevelopmentalStage.Newborn : DevelopmentalStage.Adult));
            yield return pawn;
        }
    }

    public override void PostGameStart() =>
        ColonyKits.Titles(ColonyKits.Of(Faction.OfPlayer), Find.GameInitData.startingAndOptionalPawns);
}
