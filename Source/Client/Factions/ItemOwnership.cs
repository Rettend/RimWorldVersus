using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Multiplayer.Client.Util;
using Verse.AI;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class ItemOwnership
{
    static readonly ConditionalWeakTable<Thing, Faction> owners = new();

    internal static Faction Get(Thing item)
    {
        if (item?.ParentHolder is MinifiedThing wrapper) item = wrapper;
        if (item == null || !owners.TryGetValue(item, out var faction)) return null;
        return Multiplayer.game?.worldComp?.eliminatedOwners?.Contains(faction.loadID) == true ? null : faction;
    }

    internal static void Migrate(Thing item, Faction faction)
    {
        if (PlayerRelations.Player(faction) && !Multiplayer.InInterface) Record(item, faction);
    }

    static void Record(Thing item, Faction faction)
    {
        owners.Remove(item);
        if (faction != null) owners.Add(item, faction);
    }

    internal static void Set(Thing item, Faction faction)
    {
        if (!PlayerRelations.Active || item?.def?.category != ThingCategory.Item || Multiplayer.InInterface ||
            Scribe.mode != LoadSaveMode.Inactive || faction != null && !PlayerRelations.Player(faction)) return;
        if (Get(item) != faction) Record(item, faction);
    }

    internal static bool Stock(Thing item, Faction actor) =>
        Get(item) is not { } owner || owner == actor || PlayerRelations.Allied(actor, owner);

    internal static void GiveUp(Thing item)
    {
        if (!PlayerRelations.Active || !item.Spawned || Get(item) != Faction.OfPlayer) return;
        var data = AlliedStorage.Current(item.Map);
        if (data != null && data.haulDestinationManager.SlotGroupParentAt(item.Position) == null)
            Set(item, null);
    }

    [HarmonyPatch(typeof(Designator_Forbid), nameof(Designator_Forbid.DesignateThing))]
    static class Forbid
    {
        static void Prefix(Thing t) => GiveUp(t);
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.ExposeData))]
    static class Save
    {
        static void Postfix(Thing __instance)
        {
            if (Multiplayer.Client == null || __instance.def?.category != ThingCategory.Item) return;
            Faction owner = null;
            if (Scribe.mode == LoadSaveMode.Saving &&
                (!owners.TryGetValue(__instance, out owner) || Get(__instance) == null)) return;
            Scribe_References.Look(ref owner, "mpOwner");
            if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs && owner != null) Record(__instance, owner);
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.SplitOff))]
    static class Split
    {
        static void Postfix(Thing __instance, Thing __result)
        {
            if (__instance != __result && Get(__instance) is { } owner) Set(__result, owner);
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.CanStackWith))]
    static class Stack
    {
        [System.ThreadStatic] internal static Thing planned;

        static void Postfix(Thing __instance, Thing other, ref bool __result)
        {
            if (!__result || !PlayerRelations.Active) return;
            var a = Get(__instance);
            var b = Get(other);
            if (a == b) return;
            if (__instance.ParentHolder is Pawn_CarryTracker hands)
                __result = CanCollect(a, b, hands.pawn.Faction);
            else if (other == planned)
                __result = CanCollect(a, b, Faction.OfPlayerSilentFail);
            else if (a != null && b != null && __instance.Spawned)
                __result = other.ParentHolder is Pawn_CarryTracker carrier &&
                    carrier.pawn.Faction == b && PlayerRelations.Allied(a, b) && __instance.GetSlotGroup() != null;
            else
                __result = Merges(a, b, Faction.OfPlayerSilentFail);
        }

        static bool CanCollect(Faction destination, Faction incoming, Faction actor) =>
            PlayerRelations.Player(actor) && (destination == null || destination == actor || PlayerRelations.Allied(actor, destination)) &&
            !NeutralItems.Neutral(actor, incoming);

        static bool Merges(Faction a, Faction b, Faction actor) => a == b || PlayerRelations.Allied(a, b) ||
            actor != null && (a == null || b == null) && ((a ?? b) == actor || PlayerRelations.Allied(actor, a ?? b));
    }

    [HarmonyPatch]
    static class HaulStacks
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(StoreUtility), "NoStorageBlockersIn");
            yield return AccessTools.Method(typeof(GenPlace), nameof(GenPlace.HaulPlaceBlockerIn));
            yield return AccessTools.Method(typeof(WorkGiver_Merge), nameof(WorkGiver_Merge.JobOnThing));
            yield return MpMethodUtil.GetLocalFunc(typeof(Toils_Haul), nameof(Toils_Haul.CheckForGetOpportunityDuplicate),
                localFunc: "DupeValidator");
            yield return MpMethodUtil.GetLambda(typeof(JobDriver_DoBill), nameof(JobDriver_DoBill.JumpToCollectNextIntoHandsForBill));
        }

        // Storage search runs before pickup changes the incoming stack's owner.
        static bool Fits(Thing destination, Thing incoming)
        {
            if (!PlayerRelations.Active || destination.GetSlotGroup() == null) return destination.CanStackWith(incoming);
            var previous = Stack.planned;
            Stack.planned = incoming;
            try { return destination.CanStackWith(incoming); }
            finally { Stack.planned = previous; }
        }

        static bool FitsHands(Thing incoming, Thing held) => PlayerRelations.Active && held != null
            ? held.CanStackWith(incoming) : incoming.CanStackWith(held);

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var method = AccessTools.Method(typeof(Thing), nameof(Thing.CanStackWith));
            bool storage = original.DeclaringType == typeof(StoreUtility) || original.DeclaringType == typeof(GenPlace) ||
                original.DeclaringType == typeof(WorkGiver_Merge);
            foreach (var code in instructions)
            {
                if (code.Calls(method))
                {
                    code.opcode = OpCodes.Call;
                    code.operand = AccessTools.Method(typeof(HaulStacks), storage ? nameof(Fits) : nameof(FitsHands));
                }
                yield return code;
            }
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.TryAbsorbStack))]
    static class Absorb
    {
        static void Prefix(Thing __instance, out int __state) => __state = __instance.stackCount;

        static void Postfix(Thing __instance, Thing other, int __state)
        {
            if (PlayerRelations.Active && __instance.stackCount > __state && Get(__instance) == null && Get(other) is { } owner)
                Set(__instance, owner);
        }
    }

    [HarmonyPatch(typeof(MinifyUtility), nameof(MinifyUtility.MakeMinified))]
    static class Minify
    {
        static void Postfix(Thing thing, MinifiedThing __result)
        {
            if (__result != null && PlayerRelations.Player(thing.Faction)) Set(__result, thing.Faction);
        }
    }

    static Faction Holder(IThingHolder holder) => holder switch
    {
        Pawn_CarryTracker carry => carry.pawn?.Faction,
        Pawn_InventoryTracker inventory => inventory.pawn?.Faction,
        Pawn_EquipmentTracker equipment => equipment.pawn?.Faction,
        Pawn_ApparelTracker apparel => apparel.pawn?.Faction,
        CompTransporter transporter => transporter.parent?.Faction,
        _ => null
    };

    [HarmonyPatch(typeof(ThingOwner), nameof(ThingOwner.CanAcceptAnyOf))]
    static class Accept
    {
        static bool Prefix(ThingOwner __instance, Thing item) =>
            !PlayerRelations.Active || NeutralItems.Owner(item, Holder(__instance.Owner)) == null;
    }

    [HarmonyPatch]
    static class Pickup
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ThingOwner), "NotifyAdded");
            yield return AccessTools.Method(typeof(ThingOwner), "NotifyAddedAndMergedWith");
        }

        static void Postfix(ThingOwner __instance, Thing item)
        {
            if (!PlayerRelations.Active || item.def.category != ThingCategory.Item) return;
            var holder = __instance.Owner;
            var faction = Holder(holder);
            if (!PlayerRelations.Player(faction)) return;
            if (holder is CompTransporter && Get(item) != null) return;
            if (item is MinifiedThing && holder is Pawn_CarryTracker carry &&
                carry.pawn.CurJob?.targetB.Thing is Blueprint_Install plan && plan.miniToInstall == item) return;
            Set(item, faction);
        }
    }

    [HarmonyPatch(typeof(GenDrop), nameof(GenDrop.TryDropSpawn))]
    static class Drop
    {
        static void Prefix(Thing thing)
        {
            if (!PlayerRelations.Active) return;
            if (thing.ParentHolder is not { } holder)
            {
                if (leavings != null && Get(thing) == null) Set(thing, leavings);
                return;
            }
            // Pickup already chose the minified item's owner. Cleanup can clear the install job before dropping it.
            if (holder is CompTransporter || holder is Pawn_CarryTracker && thing is MinifiedThing) return;
            if (Holder(holder) is { } faction && PlayerRelations.Player(faction)) Set(thing, faction);
        }
    }

    static Faction leavings;

    [HarmonyPatch(typeof(GenLeaving), nameof(GenLeaving.DoLeavingsFor),
        [typeof(Thing), typeof(Map), typeof(DestroyMode), typeof(CellRect), typeof(System.Predicate<IntVec3>), typeof(List<Thing>)])]
    static class Leavings
    {
        static void Prefix(Thing diedThing, out Faction __state)
        {
            __state = leavings;
            leavings = diedThing is Building && PlayerRelations.Player(diedThing.Faction) ? diedThing.Faction : null;
        }

        static void Finalizer(Faction __state) => leavings = __state;
    }

    [HarmonyPatch(typeof(GenLeaving), nameof(GenLeaving.DoLeavingsFor), typeof(TerrainDef), typeof(IntVec3), typeof(Map))]
    static class FloorLeavings
    {
        static void Prefix(TerrainDef terrain, IntVec3 cell, Map map, out Faction __state)
        {
            __state = leavings;
            if (!PlayerRelations.Active || terrain == null || terrain.temporary) return;
            int id = ColonyProperty.FloorOwner(map, cell, terrain.isFoundation);
            leavings = id > 0 ? Find.FactionManager.GetById(id) : null;
        }

        static void Finalizer(Faction __state) => leavings = __state;
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.PreTraded))]
    static class Trade
    {
        static void Prefix(Thing __instance, TradeAction action, Pawn playerNegotiator) =>
            Set(__instance, action == TradeAction.PlayerBuys ? playerNegotiator.Faction : null);
    }

    [HarmonyPatch(typeof(ResourceCounter), "ShouldCount")]
    static class Count
    {
        static bool Prefix(Thing __0) => !PlayerRelations.Active || Stock(__0, Faction.OfPlayer);
    }
}
