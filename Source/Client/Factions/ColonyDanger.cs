using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Faction), nameof(Faction.Notify_MemberTookDamage))]
internal static class ColonyDanger
{
    static void Postfix(Faction __instance, Pawn member, DamageInfo dinfo)
    {
        if (Multiplayer.Client == null || Multiplayer.game?.gameComp?.multifaction != true ||
            !__instance.IsPlayer || Current.ProgramState != ProgramState.Playing ||
            !member.SpawnedOrAnyParentSpawned || !dinfo.Def.ExternalViolenceFor(member))
            return;

        // PreApplyDamage only notifies the currently selected player.
        var map = member.MapHeld;
        if (map?.MpComp()?.factionData.TryGetValue(__instance.loadID, out var data) == true &&
            (__instance != Faction.OfPlayer || map.dangerWatcher != data.dangerWatcher))
            data.dangerWatcher.Notify_ColonistHarmedExternally();
    }
}
