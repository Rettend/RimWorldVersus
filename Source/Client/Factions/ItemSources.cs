using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

static class ItemSources
{
    [HarmonyPatch(typeof(GenRecipe), "PostProcessProduct")]
    static class Recipe
    {
        static void Postfix(Thing __result, Pawn worker)
        {
            if (worker?.Faction is { } faction) ItemOwnership.Set(__result, faction);
        }
    }

    [HarmonyPatch(typeof(FishingUtility), nameof(FishingUtility.GetCatchesFor))]
    static class Fish
    {
        static void Postfix(List<Thing> __result, Pawn pawn)
        {
            if (__result == null || pawn?.Faction == null) return;
            foreach (var item in __result) ItemOwnership.Set(item, pawn.Faction);
        }
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill))]
    static class Hunt
    {
        [System.ThreadStatic] internal static (Pawn animal, Faction owner) current;

        // Kill despawns the animal and clears designations before MakeCorpse.
        static void Prefix(Pawn __instance, DamageInfo? dinfo, out (Pawn, Faction) __state)
        {
            __state = current;
            current = default;
            if (!PlayerRelations.Active || __instance.Faction != null || !__instance.RaceProps.Animal ||
                __instance.Map is not { } map || map.MpComp() is not { } comp) return;

            current = (__instance, Winner(__instance, dinfo?.Instigator?.Faction, map.mapPawns.AllPawnsSpawned,
                comp.Residents, DesignationDefOf.Hunt));
        }

        static Faction Winner(Pawn animal, Faction killer, IReadOnlyList<Pawn> pawns, FactionMapData[] residents,
            DesignationDef hunt)
        {
            Faction hunter = null, designated = null;
            for (int i = 0; i < pawns.Count; i++)
            {
                var pawn = pawns[i];
                if (pawn.CurJob is not { } job || job.targetA.Thing != animal ||
                    !typeof(JobDriver_Hunt).IsAssignableFrom(job.def.driverClass) || !Eligible(pawn.Faction)) continue;
                if (pawn.Faction == killer) return killer;
                if (hunter == null || pawn.Faction.loadID < hunter.loadID) hunter = pawn.Faction;
            }
            foreach (var data in residents)
            {
                if (data.designationManager.DesignationOn(animal, hunt) == null) continue;
                var colony = data.colony ?? Find.FactionManager.GetById(data.factionId);
                if (!Eligible(colony)) continue;
                if (colony == killer) return killer;
                if (designated == null || colony.loadID < designated.loadID) designated = colony;
            }
            return hunter ?? designated;
        }

        static bool Eligible(Faction faction) => PlayerRelations.Player(faction) &&
            !Multiplayer.WorldComp.eliminatedOwners.Contains(faction.loadID);

        static void Finalizer((Pawn, Faction) __state) => current = __state;
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.MakeCorpse), typeof(Building_Grave), typeof(bool), typeof(float))]
    static class Death
    {
        static void Postfix(Pawn __instance, Corpse __result)
        {
            var owner = __instance.Faction ?? (Hunt.current.animal == __instance ? Hunt.current.owner : null);
            if (owner != null) ItemOwnership.Set(__result, owner);
        }
    }

    [HarmonyPatch]
    static class Production
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_PlantWork), "MakeNewToils", lambdaOrdinal: 1);
            yield return AccessTools.Method(typeof(Mineable), "TrySpawnYield", [typeof(Map), typeof(bool), typeof(Pawn)]);
            yield return AccessTools.Method(typeof(CompDeepDrill), "TryProducePortion");
            yield return AccessTools.Method(typeof(CompSpawner), nameof(CompSpawner.TryDoSpawn));
            yield return AccessTools.Method(typeof(CompHasGatherableBodyResource), nameof(CompHasGatherableBodyResource.Gathered));
            yield return AccessTools.Method(typeof(CompEggLayer), nameof(CompEggLayer.ProduceEgg));
            yield return AccessTools.Method(typeof(CompWasteProducer), nameof(CompWasteProducer.ProduceWaste));
            yield return AccessTools.Method(typeof(Building_FermentingBarrel), nameof(Building_FermentingBarrel.TakeOutBeer));
            yield return AccessTools.Method(typeof(Building_GeneExtractor), "Finish");
            yield return AccessTools.Method(typeof(Building_GeneAssembler), nameof(Building_GeneAssembler.Finish));
            yield return AccessTools.Method(typeof(Building_SubcoreScanner), "Tick");
            yield return AccessTools.Method(typeof(Building_BioferriteHarvester), nameof(Building_BioferriteHarvester.TakeOutBioferrite));
            yield return AccessTools.Method(typeof(Building_NutrientPasteDispenser), nameof(Building_NutrientPasteDispenser.TryDispenseFood));
            yield return AccessTools.Method(typeof(CompPollutionPump), "Pump");
            yield return AccessTools.Method(typeof(CompHatcher), nameof(CompHatcher.CompTick));
            yield return AccessTools.Method(typeof(CompGoldenCube), nameof(CompGoldenCube.Notify_Killed));
            yield return AccessTools.Method(typeof(CompUseEffect_DestroySelf), "DoDestroy");
            yield return AccessTools.Method(typeof(CompCerebrexCore), "DeactivateCore");
            yield return AccessTools.Method(typeof(Building_TurretGun), "ExtractShell");
            yield return AccessTools.Method(typeof(CompSpawnerItems), "SpawnItems");
            yield return AccessTools.Method(typeof(CompRefuelable), nameof(CompRefuelable.EjectFuel));
            yield return AccessTools.Method(typeof(CompRefuelable), nameof(CompRefuelable.PostDestroy));
            yield return AccessTools.Method(typeof(RoyalTitlePermitWorker_DropResources), "CallResources");
            yield return AccessTools.Method(typeof(RoyalTitlePermitWorker_DropResources), "CallResourcesToCaravan");
            foreach (var effect in new[] { typeof(CompAbilityEffect_PsychicSlaughter), typeof(CompAbilityEffect_Transmute) })
                yield return AccessTools.Method(effect, "Apply", [typeof(LocalTargetInfo), typeof(LocalTargetInfo)]);

            yield return MpMethodUtil.GetLambda(typeof(Toils_Recipe), nameof(Toils_Recipe.MakeUnfinishedThingIfNeeded));
            yield return MpMethodUtil.GetLambda(typeof(Toils_Interpersonal), nameof(Toils_Interpersonal.ExtractHemogen));
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_Forage), "CompleteForageToil");
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_DisassembleMech), "MakeNewToils", lambdaOrdinal: 1);
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_ExtractBioferrite), "MakeNewToils", lambdaOrdinal: 2);
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_ExtractSkull), "MakeNewToils", lambdaOrdinal: 2);
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_RemoveMechlink), "MakeNewToils", lambdaOrdinal: 2);
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_RemovePaintBuilding), "MakeNewToils", lambdaOrdinal: 1);
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_RemovePaintFloor), "MakeNewToils", lambdaOrdinal: 2);
        }

        static Thing Made(Thing item, object source)
        {
            if (!PlayerRelations.Active) return item;
            var faction = source switch
            {
                Thing thing => thing.Faction,
                CompCerebrexCore core => core.interactedPawn?.Faction,
                ThingComp comp => comp.parent.Faction ?? ItemOwnership.Get(comp.parent),
                JobDriver driver => driver.pawn.Faction,
                Toil toil => toil.actor.Faction,
                RoyalTitlePermitWorker_DropResources permit => permit.CasterPawn?.Faction,
                CompAbilityEffect effect => effect.parent.pawn.Faction,
                _ => null
            };
            if (faction != null) ItemOwnership.Set(item, faction);
            return item;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var make = original.DeclaringType == typeof(Building_TurretGun)
                ? AccessTools.Method(typeof(CompChangeableProjectile), nameof(CompChangeableProjectile.RemoveShell))
                : AccessTools.Method(typeof(ThingMaker), nameof(ThingMaker.MakeThing));
            foreach (var code in instructions)
            {
                yield return code;
                if (!code.Calls(make)) continue;
                if (original.DeclaringType == typeof(Mineable))
                    yield return new CodeInstruction(OpCodes.Ldarg_3);
                else if (original.DeclaringType == typeof(CompHasGatherableBodyResource) ||
                         original.Name == "CallResourcesToCaravan")
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    var outer = original.DeclaringType.DeclaringType;
                    if (outer == typeof(Toils_Recipe) || outer == typeof(Toils_Interpersonal))
                        yield return CodeInstruction.LoadField(original.DeclaringType, "toil");
                    else if (outer == typeof(JobDriver_PlantWork))
                        yield return CodeInstruction.LoadField(original.DeclaringType, "<>4__this");
                }
                yield return CodeInstruction.Call(typeof(Production), nameof(Made));
            }
        }
    }

    [HarmonyPatch]
    static class Feedstock
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Building_NutrientPasteDispenser), "FindFeedInAnyHopper");
            yield return AccessTools.Method(typeof(Building_NutrientPasteDispenser), "HasEnoughFeedstockInHoppers");
        }

        static bool Accepts(Thing food, Building_NutrientPasteDispenser dispenser) =>
            Building_NutrientPasteDispenser.IsAcceptableFeedstock(food.def) &&
            NeutralItems.Owner(food, dispenser.Faction) == null;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var accept = AccessTools.Method(typeof(Building_NutrientPasteDispenser), "IsAcceptableFeedstock");
            var codes = instructions.ToList();
            int i = codes.FindIndex(code => code.Calls(accept));
            if (i < 1 || !codes[i - 1].LoadsField(AccessTools.Field(typeof(Thing), nameof(Thing.def))))
                throw new System.InvalidOperationException("Missing hopper feedstock check");
            codes[i - 1] = CodeInstruction.LoadArgument(0).MoveLabelsFrom(codes[i - 1]);
            codes[i].operand = AccessTools.Method(typeof(Feedstock), nameof(Accepts));
            return codes;
        }
    }

    [HarmonyPatch(typeof(QuestPart_SpawnThing), nameof(QuestPart.Notify_QuestSignalReceived))]
    static class SpawnReward
    {
        static void Prefix(QuestPart_SpawnThing __instance, Signal signal)
        {
            if (PlayerRelations.Active && signal.tag == __instance.inSignal &&
                Delivery.Recipient(__instance.quest) is { } owner)
                ItemOwnership.Set(__instance.thing, owner);
        }
    }

    [HarmonyPatch]
    static class Rewards
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(QuestPart_DropPods), nameof(QuestPart.Notify_QuestSignalReceived));
            yield return AccessTools.Method(typeof(QuestPart_GiveNearPawn), nameof(QuestPart.Notify_QuestSignalReceived));
        }

        static void Deliver(QuestPart part, List<Thing> items)
        {
            if (!PlayerRelations.Active || Delivery.Recipient(part.quest) is not { } owner ||
                part is QuestPart_DropPods pods && pods.faction?.HostileTo(owner) == true) return;
            foreach (var item in items) ItemOwnership.Set(item, owner);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var field = AccessTools.Field(original.DeclaringType,
                original.DeclaringType == typeof(QuestPart_DropPods) ? "tmpThingsToDrop" : "tmpThingsToGive");
            bool pending = false;
            foreach (var code in instructions)
            {
                yield return code;
                if (code.LoadsField(field)) pending = true;
                if (!pending || !code.Calls(AccessTools.Method(typeof(List<Thing>), "RemoveAll"))) continue;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, field);
                yield return CodeInstruction.Call(typeof(Rewards), nameof(Deliver));
                pending = false;
            }
        }
    }

    [HarmonyPatch(typeof(ActiveTransporter), "PodOpen")]
    static class Pod
    {
        static void Prefix(ActiveTransporter __instance)
        {
            if (!PlayerRelations.Active || ShipOwnership.Sender(__instance.Contents) is not { } sender) return;
            foreach (var item in __instance.Contents.innerContainer)
                if (ItemOwnership.Get(item) == null) ItemOwnership.Set(item, sender);
        }
    }

    [HarmonyPatch(typeof(IncidentWorker_ResourcePodCrash), "TryExecuteWorker")]
    static class Cargo
    {
        static void Deliver(List<Thing> things, IncidentParms parms)
        {
            if (SharedMapIncidentContext.ReceivingFaction(parms.target as Map) is not { } recipient) return;
            foreach (var item in things) ItemOwnership.Set(item, recipient);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                yield return code;
                if (code.operand is not MethodInfo { Name: "Generate", ReturnType: var type } || type != typeof(List<Thing>)) continue;
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return CodeInstruction.Call(typeof(Cargo), nameof(Deliver));
            }
        }
    }
}
