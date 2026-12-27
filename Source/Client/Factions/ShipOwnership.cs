using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(TransportShip), nameof(TransportShip.ExposeData))]
static class ShipOwnership
{
    sealed class Receiver { internal Faction faction; }
    static readonly ConditionalWeakTable<TransportShip, Receiver> owners = new();

    internal static void Record(TransportShip ship, Faction owner)
    {
        if (ship != null && PlayerRelations.Active && PlayerRelations.Player(owner))
            owners.GetOrCreateValue(ship).faction = owner;
    }

    internal static Faction Owner(TransportShip ship) =>
        ship != null && owners.TryGetValue(ship, out var saved) ? saved.faction : null;

    internal static Faction Owner(Thing thing) =>
        thing is ThingWithComps parent ? Owner(parent.GetComp<CompShuttle>()?.shipParent) : null;

    static void Postfix(TransportShip __instance)
    {
        if (Scribe.mode == LoadSaveMode.Saving && !owners.TryGetValue(__instance, out _)) return;
        Scribe_References.Look(ref owners.GetOrCreateValue(__instance).faction, "mpShipFaction");
    }
}

[HarmonyPatch(typeof(RoyalTitlePermitWorker_CallShuttle), nameof(RoyalTitlePermitWorker_CallShuttle.CallShuttle))]
static class PermitShuttle
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var make = AccessTools.Method(typeof(TransportShipMaker), nameof(TransportShipMaker.MakeTransportShip));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(make)) continue;
            yield return new CodeInstruction(OpCodes.Dup);
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(PermitShuttle), nameof(Record)));
        }
    }

    static void Record(TransportShip ship, RoyalTitlePermitWorker_CallShuttle permit) =>
        ShipOwnership.Record(ship, permit.CasterPawn?.Faction);
}

[HarmonyPatch(typeof(CompShuttle), nameof(CompShuttle.IsAllowed))]
static class ShuttlePassengers
{
    static bool Prefix(CompShuttle __instance, Thing t)
    {
        if (!PlayerRelations.Active || t is not Pawn pawn) return true;
        var owner = ShipOwnership.Owner(__instance.shipParent) ?? __instance.parent.Faction;
        return !PlayerRelations.Pair(owner, CommandTarget.Owner(pawn));
    }
}

[HarmonyPatch]
static class ShuttleContext
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(CompShuttle), nameof(CompShuttle.AllRequiredThingsLoaded));
        yield return AccessTools.PropertyGetter(typeof(CompShuttle), nameof(CompShuttle.Autoloadable));
        yield return AccessTools.Method(typeof(CompShuttle), nameof(CompShuttle.CompInspectStringExtra));
        yield return AccessTools.Method(typeof(CompShuttle), nameof(CompShuttle.IsAllowed));
        yield return AccessTools.Method(typeof(CompShuttle), nameof(CompShuttle.CheckAutoload));
        yield return AccessTools.Method(typeof(ShipJob_FlyAway), nameof(ShipJob_FlyAway.TryStart));
        yield return AccessTools.Method(typeof(ShipJob_Wait), nameof(ShipJob_Wait.TickInterval));
    }

    static void Prefix(object __instance, out bool __state)
    {
        __state = false;
        if (!PlayerRelations.Active) return;
        var owner = __instance is CompShuttle comp
            ? ShipOwnership.Owner(comp.shipParent) ?? comp.parent.Faction
            : ShipOwnership.Owner(((ShipJob)__instance).transportShip);
        if (!PlayerRelations.Player(owner) || owner == Faction.OfPlayer) return;
        FactionExtensions.PushFaction(null, owner, force: true);
        __state = true;
    }

    static void Finalizer(bool __state)
    {
        if (__state) FactionExtensions.PopFaction();
    }
}

[HarmonyPatch]
static class ShuttleCounts
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(CompShuttle), nameof(CompShuttle.ContainedColonistCount));
        yield return AccessTools.PropertyGetter(typeof(CompShuttle), nameof(CompShuttle.HasPilot));
        yield return AccessTools.Method(typeof(CompShuttle), nameof(CompShuttle.IsAllowedNow));
        yield return AccessTools.Method(typeof(CompShuttle), nameof(CompShuttle.SendLaunchedSignals));
        yield return AccessTools.Method(typeof(QuestPart_LendColonistsToFaction), nameof(QuestPart_LendColonistsToFaction.Enable));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var free = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.IsFreeColonist));
        var colonist = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.IsColonist));
        foreach (var instruction in instructions)
        {
            if (!instruction.Calls(free) && !instruction.Calls(colonist))
            {
                yield return instruction;
                continue;
            }
            yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
            yield return new CodeInstruction(instruction.Calls(free) ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ShuttleCounts), nameof(Counts)));
        }
    }

    static bool Counts(Pawn pawn, object source, bool free)
    {
        if (!PlayerRelations.Active) return free ? pawn.IsFreeColonist : pawn.IsColonist;
        var owner = source is CompShuttle comp ? ShipOwnership.Owner(comp.shipParent) ?? comp.parent.Faction :
            Delivery.Recipient(((QuestPart)source).quest);
        return (!PlayerRelations.Player(owner) || pawn.Faction == owner) &&
               pawn.Faction?.IsPlayer == true && pawn.RaceProps.Humanlike &&
               (!pawn.IsSlave || pawn.guest.SlaveIsSecure) && !pawn.IsSubhuman &&
               (!free || pawn.HostFaction == null);
    }
}
