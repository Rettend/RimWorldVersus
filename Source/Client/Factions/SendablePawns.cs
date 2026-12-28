using System.Collections.Generic;
using System.Reflection;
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

    internal static bool Available(Thing thing, Faction actor)
    {
        if (!PlayerRelations.Active) return true;
        if (actor == null || actor != Faction.OfPlayer || NeutralItems.Owner(thing, actor) != null) return false;

        for (var current = thing; !current.DestroyedOrNull(); current = ThingOwnerUtility.GetFirstParentThing(current))
        {
            // A carrier owns its inventory even when standing on another colony's shelf.
            if (current is Pawn pawn) return Allowed(pawn, actor);
            if (current is Building and IHaulDestination && current != thing && current.Spawned &&
                PlayerRelations.Allied(actor, current.Faction)) return true;
            if (!CommandTarget.Allowed(current, actor) || !ColonyStock.Available(current)) return false;
            if (current.Spawned) return true;
        }
        return false;
    }

    internal static bool Validate(List<TransferableOneWay> items, Faction actor)
    {
        if (!PlayerRelations.Active) return true;
        foreach (var row in items)
        {
            int remaining = row.CountToTransferToDestination;
            foreach (var thing in row.things)
            {
                if (remaining <= 0) break;
                if (!Available(thing, actor) || AlliedLoading.Committed(thing, actor)) return false;
                remaining -= thing.stackCount;
            }
            if (remaining > 0) return false;
        }
        return true;
    }
}

[HarmonyPatch]
static class SendableItems
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.AddToTransferables));
        yield return AccessTools.Method(typeof(Dialog_SplitCaravan), nameof(Dialog_SplitCaravan.AddToTransferables));
        yield return AccessTools.Method(typeof(Dialog_LoadTransporters), nameof(Dialog_LoadTransporters.AddToTransferables));
        yield return AccessTools.Method(typeof(Dialog_EnterPortal), nameof(Dialog_EnterPortal.AddToTransferables));
    }

    static bool Prefix(Thing t) => !PlayerRelations.Active ||
        SendablePawns.Available(t, Faction.OfPlayer) && !AlliedLoading.Committed(t, Faction.OfPlayer);
}
