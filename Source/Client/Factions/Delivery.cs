using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.QuestGen;
using Verse;

namespace Multiplayer.Client.Factions;

static class Delivery
{
    sealed class Receiver { internal Faction faction; }
    static readonly ConditionalWeakTable<ShipJob_Arrive, Receiver> receivers = new();

    internal static void Record(ShipJob_Arrive source, Faction faction)
    {
        if (PlayerRelations.Active && PlayerRelations.Player(faction))
            receivers.GetOrCreateValue(source).faction = faction;
    }

    internal static void Expose(ShipJob_Arrive source)
    {
        if (Scribe.mode == LoadSaveMode.Saving && !receivers.TryGetValue(source, out _)) return;
        Scribe_References.Look(ref receivers.GetOrCreateValue(source).faction, "mpDeliveryFaction");
    }

    internal static Faction Recipient(ShipJob_Arrive job) =>
        receivers.TryGetValue(job, out var saved) && saved.faction != null ? saved.faction : job.mapOfPawn?.Faction;

    internal static Faction Recipient(Quest quest) =>
        quest != null && quest.TryGetPlayerFaction(out var owner) ? owner : null;

    internal static Faction Owner(Map map)
    {
        if (!PlayerRelations.Active) return null;
        var faction = SharedMapIncidentContext.ReceivingFaction(map) ?? Faction.OfPlayer;
        return SharedMapIncidentContext.IsSharedResident(map, faction) ? faction : null;
    }

    internal static IEnumerable<IntVec3> Locations(Map map, Faction owner)
    {
        var buildings = map.listerBuildings.allBuildingsColonist.Where(b => b.Faction == owner)
            .OrderBy(b => b.def.IsOrbitalTradeBeacon && (b.TryGetComp<CompPowerTrader>()?.PowerOn ?? true) ? 0 : 1)
            .ThenBy(b => b.thingIDNumber);
        foreach (var building in buildings)
            yield return building.Position;
        foreach (var pawn in map.mapPawns.FreeHumanlikesSpawnedOfFaction(owner).OrderBy(p => p.thingIDNumber))
            yield return pawn.Position;
    }

    internal static IntVec3 Closest(Map map, Faction owner, System.Predicate<IntVec3> valid)
    {
        var anchor = Locations(map, owner).FirstOrDefault(IntVec3.Invalid);
        if (!anchor.IsValid) return CellFinderLoose.RandomCellWith(valid, map);
        foreach (var cell in map.AllCells.OrderBy(c => c.DistanceToSquared(anchor)))
            if (valid(cell)) return cell;
        return CellFinderLoose.RandomCellWith(valid, map);
    }

    internal static bool Drop(Map map, ref IntVec3 result)
    {
        if (Owner(map) is not { } owner) return true;
        foreach (var center in Locations(map, owner))
            if (DropCellFinder.TryFindDropSpotNear(center, map, out result, false, false))
                return false;

        result = Closest(map, owner, c => DropCellFinder.IsGoodDropSpot(c, map, false, false));
        return false;
    }
}

[HarmonyPatch(typeof(ShipJob_Arrive), nameof(ShipJob_Arrive.ExposeData))]
static class SaveShuttleRecipient
{
    static void Postfix(ShipJob_Arrive __instance) => Delivery.Expose(__instance);
}

[HarmonyPatch(typeof(QuestPart_AddShipJob_Arrive), nameof(QuestPart_AddShipJob_Arrive.GetShipJob))]
static class RecordShuttleRecipient
{
    static void Postfix(QuestPart_AddShipJob_Arrive __instance, ShipJob __result)
    {
        if (PlayerRelations.Active && __result is ShipJob_Arrive job)
        {
            var owner = Delivery.Recipient(__instance.quest) ?? __instance.mapOfPawn?.Faction;
            Delivery.Record(job, owner);
            ShipOwnership.Record(__instance.transportShip, owner);
        }
    }
}

[HarmonyPatch]
static class DeliveryContext
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(QuestPart_DropPods), nameof(QuestPart.Notify_QuestSignalReceived));
        yield return AccessTools.Method(typeof(QuestPart_GiveNearPawn), nameof(QuestPart.Notify_QuestSignalReceived));
        yield return AccessTools.Method(typeof(QuestPart_SpawnThing), nameof(QuestPart.Notify_QuestSignalReceived));
        yield return AccessTools.Method(typeof(QuestPart_LendColonistsToFaction), "Complete");
        yield return AccessTools.Method(typeof(QuestPart_LendColonistsToFaction), "ReturnDead");
        yield return AccessTools.Method(typeof(QuestPart_AddShipJob_Arrive), nameof(QuestPart_AddShipJob_Arrive.GetShipJob));
        yield return AccessTools.Method(typeof(ShipJob_Arrive), nameof(ShipJob_Arrive.TryStart));
    }

    static void Prefix(object __instance, out SharedMapIncidentContext.Scope __state)
    {
        __state = default;
        if (!PlayerRelations.Active) return;
        var recipient = __instance is QuestPart part ? Delivery.Recipient(part.quest) : Delivery.Recipient((ShipJob_Arrive)__instance);
        if (__instance is ShipJob_Arrive arrivalJob)
        {
            recipient = ShipOwnership.Owner(arrivalJob.transportShip) ?? recipient;
            ShipOwnership.Record(arrivalJob.transportShip, recipient);
        }
        Map map = __instance switch
        {
            QuestPart_DropPods pods => pods.mapParent?.Map,
            QuestPart_GiveNearPawn gift => gift.nearPawn?.MapHeld,
            QuestPart_SpawnThing spawn => spawn.MapParent?.Map,
            QuestPart_LendColonistsToFaction lend => lend.returnMap?.Map,
            QuestPart_AddShipJob_Arrive arrival => arrival.mapOfPawn?.MapHeld ?? arrival.mapParent?.Map,
            ShipJob_Arrive job => job.mapOfPawn?.MapHeld ?? job.mapParent?.Map,
            _ => null
        };
        if (SharedMapIncidentContext.IsSharedResident(map, recipient))
            __state = SharedMapIncidentContext.Enter(map, recipient);
    }

    static void Finalizer(SharedMapIncidentContext.Scope __state) => __state.Dispose();
}

[HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.TradeDropSpot))]
static class ColonyDropSpot
{
    static bool Prefix(Map map, ref IntVec3 __result) => Delivery.Drop(map, ref __result);
}

[HarmonyPatch(typeof(QuestPart_DropPods), nameof(QuestPart_DropPods.GetRandomDropSpot))]
static class QuestDropSpot
{
    static bool Prefix(QuestPart_DropPods __instance, ref IntVec3 __result) =>
        !PlayerRelations.Active || __instance.faction?.HostileTo(Faction.OfPlayer) == true || Delivery.Drop(__instance.mapParent.Map, ref __result);
}

[HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.TryFindSafeLandingSpotCloseToColony))]
static class ColonyLandingSpot
{
    static bool Prefix(Map map, IntVec2 size, Faction faction, int borderWidth, ref IntVec3 __result)
    {
        if (Delivery.Owner(map) is not { } owner) return true;
        using var scope = SharedMapIncidentContext.Enter(map, owner);
        size.x += borderWidth;
        size.z += borderWidth;
        foreach (var center in Delivery.Locations(map, owner))
            if (DropCellFinder.TryFindDropSpotNear(center, map, out __result, false, false, false, size) &&
                DropCellFinder.SkyfallerCanLandAt(__result, map, size, faction))
                return false;
        __result = Delivery.Closest(map, owner, c => DropCellFinder.SkyfallerCanLandAt(c, map, size, faction) &&
            !c.Roofed(map) && !c.GetTerrain(map).IsWater);
        return false;
    }
}

[HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.IsSafeDropSpot))]
static class LandingReachability
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var parent = AccessTools.PropertyGetter(typeof(Map), nameof(Map.ParentFaction));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(parent)) continue;
            yield return CodeInstruction.LoadArgument(1);
            yield return CodeInstruction.Call(typeof(SharedMapIncidentTargets), nameof(SharedMapIncidentTargets.ParentFaction));
        }
    }
}

[HarmonyPatch(typeof(ListerBuildings), nameof(ListerBuildings.ColonistsHaveBuildingWithPowerOn))]
static class OwnTradeBeacon
{
    static void Postfix(ListerBuildings __instance, ThingDef def, ref bool __result)
    {
        if (!__result || !PlayerRelations.Active || def != ThingDefOf.OrbitalTradeBeacon) return;
        __result = __instance.AllBuildingsColonistOfDef(def).Any(b =>
        {
            var actor = SharedMapIncidentContext.ReceivingFaction(b.Map) ?? Faction.OfPlayer;
            return (b.Faction == actor || PlayerRelations.Allied(actor, b.Faction)) &&
                (b.TryGetComp<CompPowerTrader>()?.PowerOn ?? true);
        });
    }
}