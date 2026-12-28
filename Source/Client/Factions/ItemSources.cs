using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;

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

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.MakeCorpse), typeof(Building_Grave), typeof(bool), typeof(float))]
    static class Death
    {
        static void Postfix(Pawn __instance, Corpse __result)
        {
            if (__instance.Faction != null) ItemOwnership.Set(__result, __instance.Faction);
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
        }

        static Thing Made(Thing item, object source)
        {
            var faction = source is Thing thing ? thing.Faction : (source as ThingComp)?.parent.Faction;
            if (faction != null) ItemOwnership.Set(item, faction);
            return item;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var make = AccessTools.Method(typeof(ThingMaker), nameof(ThingMaker.MakeThing));
            foreach (var code in instructions)
            {
                yield return code;
                if (!code.Calls(make)) continue;
                if (original.DeclaringType == typeof(Mineable))
                    yield return new CodeInstruction(OpCodes.Ldarg_3);
                else if (original.DeclaringType == typeof(CompHasGatherableBodyResource))
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                else if (typeof(ThingComp).IsAssignableFrom(original.DeclaringType) ||
                    original.DeclaringType == typeof(Building_FermentingBarrel))
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                else
                    yield return CodeInstruction.LoadLocal(original.GetMethodBody().LocalVariables
                        .First(v => v.LocalType == typeof(Pawn)).LocalIndex);
                yield return CodeInstruction.Call(typeof(Production), nameof(Made));
            }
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
