using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Persistent;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class CommandOwnership
{
    static bool OwnsCaptive(Pawn pawn, Faction actor) =>
        PlayerRelations.Player(actor) && (pawn.IsPrisoner ? pawn.HostFaction == actor : pawn.IsSlave && pawn.Faction == actor);

    static bool OwnsStack(BillStack stack, Faction actor) => stack?.billGiver switch
    {
        Building building => building.Spawned && building.Faction == actor && PlayerRelations.Player(actor),
        Pawn pawn when pawn.IsPrisoner || pawn.IsSlave => OwnsCaptive(pawn, actor),
        _ => true
    };

    static bool Allowed(object obj, Faction actor) => obj switch
    {
        BillStack stack => OwnsStack(stack, actor),
        Bill bill => OwnsStack(bill.billStack, actor),
        BillConfigWrapper config => config.Bill != null && OwnsStack(config.Bill.billStack, actor),
        Pawn_GuestTracker guest => OwnsCaptive(guest.pawn, actor),
        MpTradeSession session => PlayerRelations.Player(actor) && session.NegotiatorFaction == actor,
        MpTransferableReference { session: MpTradeSession trade } => Allowed(trade, actor),
        _ => true
    };

    internal static bool Field(object target, string path)
    {
        if (!PlayerRelations.Active) return true;
        var actor = TickPatch.currentExecutingCmdFaction;
        if (target is Pawn pawn && path.Contains("/guest/"))
            return OwnsCaptive(pawn, actor);
        return Allowed(target, actor);
    }

    internal static bool Method(MethodInfo method, object target, object[] args, bool syncedSelection)
    {
        if (!PlayerRelations.Active) return true;
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!Allowed(target, actor) || args.Any(arg => !Allowed(arg, actor))) return false;
        if (!syncedSelection) return true;

        // SyncUtil installed the selection serialized with this command.
        for (var type = method.DeclaringType; type != null; type = type.DeclaringType)
        {
            if (type == typeof(ITab_Bills))
                return Find.Selector.SingleSelectedThing is Building_WorkTable table && OwnsStack(table.billStack, actor);
            if (type == typeof(ITab_Pawn_Visitor))
                return Find.Selector.SingleSelectedThing is Pawn pawn && OwnsCaptive(pawn, actor);
        }
        return true;
    }
}

[HarmonyPatch(typeof(MapPawns), nameof(MapPawns.RegisterPawn))]
static class CaptiveRegistration
{
    // The map's backing lists must include every colony, even during load.
    [ThreadStatic] internal static int depth;
    static void Prefix() => depth++;
    static void Finalizer() => depth--;
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.IsPrisonerOfColony), MethodType.Getter)]
static class ColonyPrisoner
{
    static void Postfix(Pawn __instance, ref bool __result)
    {
        if (__result && CaptiveRegistration.depth == 0 && PlayerRelations.Active)
            __result = __instance.HostFaction == Faction.OfPlayer;
    }
}

[HarmonyPatch(typeof(Pawn), nameof(Pawn.IsSlaveOfColony), MethodType.Getter)]
static class ColonySlave
{
    static void Postfix(Pawn __instance, ref bool __result)
    {
        if (__result && CaptiveRegistration.depth == 0 && PlayerRelations.Active)
            __result = __instance.Faction == Faction.OfPlayer;
    }
}

[HarmonyPatch]
static class ColonyCaptives
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.PrisonersOfColonySpawned));
        yield return AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.SlavesOfColonySpawned));
        yield return AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.SlavesAndPrisonersOfColonySpawned));
    }

    static void Postfix(ref List<Pawn> __result)
    {
        if (PlayerRelations.Active && __result.Count != 0)
            __result = __result.FindAll(p => (p.IsPrisoner ? p.HostFaction : p.Faction) == Faction.OfPlayer);
    }
}

[HarmonyPatch(typeof(RecruitUtility), nameof(RecruitUtility.Recruit))]
static class RecruitOwnCaptives
{
    static bool Prefix(Pawn pawn, Faction faction) => !PlayerRelations.Active || !PlayerRelations.Player(faction) ||
        (!pawn.IsPrisoner && !pawn.IsSlave) || (pawn.IsPrisoner ? pawn.HostFaction : pawn.Faction) == faction;
}