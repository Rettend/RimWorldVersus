using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(CompPowerTrader), nameof(CompPowerTrader.SetUpPowerVars))]
static class ColonyPowerConsumption
{
    static void Prefix(CompPowerTrader __instance, ref ResearchManager __state)
    {
        if (!PlayerRelations.Active || __instance.Props.powerUpgrades.NullOrEmpty() ||
            __instance.parent.Faction is not { IsPlayer: true } owner ||
            Multiplayer.game.worldComp?.factionData.TryGetValue(owner.loadID, out var data) != true ||
            data.researchManager == null || data.researchManager == Find.ResearchManager) return;
        __state = Find.ResearchManager;
        Current.Game.researchManager = data.researchManager;
    }

    static void Finalizer(ResearchManager __state)
    {
        if (__state != null) Current.Game.researchManager = __state;
    }
}

[HarmonyPatch(typeof(CompProperties_Useable_CallBossgroup), nameof(CompProperties_Useable_CallBossgroup.Notify_PostUnlockedByResearch))]
static class ReceivedBossResearch
{
    static bool Prefix() => !AlliedResearch.Receiving;
}
