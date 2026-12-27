using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(CaravanFormingUtility), nameof(CaravanFormingUtility.AllSendablePawns))]
static class SendablePawns
{
    internal static bool Allowed(Pawn pawn, Faction actor)
    {
        if (pawn.IsPrisoner || pawn.IsSlave) return Captivity.Captor(pawn) == actor;
        return !PlayerRelations.Player(pawn.Faction) || pawn.Faction == actor;
    }

    static void Postfix(List<Pawn> __result)
    {
        if (!PlayerRelations.Active) return;
        var actor = Faction.OfPlayer;
        __result.RemoveAll(pawn => !Allowed(pawn, actor));
    }

    internal static bool Validate(List<TransferableOneWay> items, Faction actor)
    {
        if (!PlayerRelations.Active) return true;
        foreach (var item in items)
            if (item.CountToTransferToDestination > 0)
                foreach (var thing in item.things)
                    if (thing is Pawn pawn && !Allowed(pawn, actor)) return false;
        return true;
    }
}
