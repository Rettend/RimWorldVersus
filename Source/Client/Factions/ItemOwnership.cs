using System.Collections.Generic;
using System.Reflection;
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
        static void Postfix(Thing __instance, Thing other, ref bool __result)
        {
            if (!__result || !PlayerRelations.Active) return;
            __result = Merges(Get(__instance), Get(other), Faction.OfPlayerSilentFail);
        }

        // Unclaimed goods have to fit on a colony's own stacks, or full storage could never take them.
        static bool Merges(Faction a, Faction b, Faction actor) => a == b || PlayerRelations.Allied(a, b) ||
            actor != null && (a == null || b == null) && ((a ?? b) == actor || PlayerRelations.Allied(actor, a ?? b));
    }

    [HarmonyPatch]
    static class Absorb
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Thing), nameof(Thing.TryAbsorbStack));
            yield return AccessTools.Method(typeof(ThingWithComps), nameof(Thing.TryAbsorbStack));
        }

        static void Prefix(Thing __instance, Thing other)
        {
            if (PlayerRelations.Active && Get(__instance) == null && Get(other) is { } owner && __instance.CanStackWith(other))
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
            if (holder is CompTransporter) return;
            if (Holder(holder) is { } faction) Set(thing, PlayerRelations.Player(faction) ? faction : null);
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
