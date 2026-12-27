using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Native = RimWorld.CompDissolutionEffect_Goodwill;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Faction), nameof(Faction.CheckReachNaturalGoodwill))]
static class NaturalGoodwill
{
    internal sealed class Timer { internal int ticks; }
    static readonly ConditionalWeakTable<FactionRelation, Timer> timers = new();

    internal static Timer For(FactionRelation relation) => timers.GetOrCreateValue(relation);

    internal static int Advance(FactionRelation relation, int natural)
    {
        int difference = natural - relation.baseGoodwill;
        var timer = For(relation);
        if (Math.Abs(difference) <= 50)
        {
            timer.ticks = 0;
            return 0;
        }
        if (++timer.ticks < 3000000) return 0;
        timer.ticks = 0;
        return Math.Sign(difference) * Math.Min(10, Math.Abs(difference) - 50);
    }

    static bool Prefix(Faction __instance)
    {
        if (!PlayerRelations.Active) return true;
        if (__instance.IsPlayer || !__instance.HasGoodwill || __instance.def.permanentEnemy) return false;
        int natural = __instance.NaturalGoodwill;
        foreach (var relation in __instance.relations)
        {
            var player = relation.other;
            if (!PlayerRelations.Player(player) || player.defeated) continue;
            int amount = Advance(relation, natural);
            if (amount == 0 || !PlayerRelations.Participating(player)) continue;
            FactionExtensions.PushFaction(null, player, force: true);
            try
            {
                __instance.TryAffectGoodwillWith(player, amount, canSendMessage: true,
                    canSendHostilityLetter: !__instance.temporary, reason: HistoryEventDefOf.ReachNaturalGoodwill);
            }
            finally { FactionExtensions.PopFaction(); }
        }
        return false;
    }
}

[HarmonyPatch(typeof(FactionRelation), nameof(FactionRelation.ExposeData))]
static class SaveGoodwillTimer
{
    static void Postfix(FactionRelation __instance) =>
        Scribe_Values.Look(ref NaturalGoodwill.For(__instance).ticks, "mpNaturalGoodwillTicks");
}

internal sealed class WasteEvent : IExposable
{
    internal int owner;
    internal PlanetTile tile;
    internal int amount;

    public void ExposeData()
    {
        Scribe_Values.Look(ref owner, "owner");
        Scribe_Values.Look(ref tile, "tile");
        Scribe_Values.Look(ref amount, "amount");
    }
}

internal sealed class WasteGoodwill(World world) : WorldComponent(world)
{
    internal List<WasteEvent> pending = new();

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref pending, "events", LookMode.Deep);
        pending ??= new();
    }

    internal static Faction Responsible(Thing pack)
    {
        for (var holder = pack?.ParentHolder; holder != null; holder = holder.ParentHolder)
        {
            if (holder is WorldObject travel && PlayerRelations.Player(travel.Faction)) return travel.Faction;
            if (holder is Pawn pawn && PlayerRelations.Player(pawn.Faction)) return pawn.Faction;
            if (holder is ThingComp comp && PlayerRelations.Player(comp.parent.Faction)) return comp.parent.Faction;
        }
        if (PlayerRelations.Player(WasteTransport.sender)) return WasteTransport.sender;
        if (PlayerRelations.Player(TickPatch.currentExecutingCmdFaction)) return TickPatch.currentExecutingCmdFaction;
        if (WasteSource.Owner(pack) is { } source) return source;
        if (PlayerRelations.Player(pack?.Faction)) return pack.Faction;
        return WasteMapRemoval.owner ?? pack?.MapHeld?.ParentFaction;
    }

    internal static void Capture(int before, Thing pack)
    {
        var native = Native.pendingGoodwillEvents;
        if (!PlayerRelations.Active || native.Count <= before) return;
        var item = native[before];
        native.RemoveAt(before);
        var player = Responsible(pack);
        if (PlayerRelations.Player(player))
            Find.World.GetComponent<WasteGoodwill>().pending.Add(new WasteEvent
                { owner = player.loadID, tile = item.tile, amount = item.amount });
    }

    internal static void Update()
    {
        Native.WorldUpdate();
        if (!PlayerRelations.Active) return;
        var queue = Find.World.GetComponent<WasteGoodwill>();
        if (queue.pending.Count == 0) return;
        var events = queue.pending;
        queue.pending = new();
        foreach (var group in events.GroupBy(e => e.owner))
        {
            var player = Find.FactionManager.GetById(group.Key);
            if (!PlayerRelations.Player(player)) continue;
            FactionExtensions.PushFaction(null, player, force: true);
            try
            {
                foreach (var e in group)
                    Native.pendingGoodwillEvents.Add(new Native.GoodwillPollutionEvent { tile = e.tile, amount = e.amount });
                Native.WorldUpdate();
            }
            finally
            {
                Native.pendingGoodwillEvents.Clear();
                FactionExtensions.PopFaction();
            }
        }
    }
}

[HarmonyPatch(typeof(TravellingTransporters), nameof(TravellingTransporters.DoArrivalAction))]
static class WasteTransport
{
    // DoArrivalAction detaches every pod before notifying its contents.
    [ThreadStatic] internal static Faction sender;
    static void Prefix(TravellingTransporters __instance, out Faction __state)
    {
        __state = sender;
        sender = __instance.Faction;
        if (!PlayerRelations.Active || !PlayerRelations.Player(sender)) return;
        foreach (var pod in __instance.transporters)
            foreach (var item in pod.innerContainer)
                WasteSource.Record(item, sender);
    }

    static void Finalizer(Faction __state) => sender = __state;
}

[HarmonyPatch(typeof(Game), nameof(Game.DeinitAndRemoveMap))]
static class WasteMapRemoval
{
    [ThreadStatic] internal static Faction owner;

    static void Prefix(Map map, out Faction __state)
    {
        __state = owner;
        owner = map?.ParentFaction;
    }

    static void Finalizer(Faction __state) => owner = __state;
}

[HarmonyPatch(typeof(CompDissolution), nameof(CompDissolution.PostExposeData))]
static class WasteSource
{
    sealed class Sender { internal Faction faction; }
    static readonly ConditionalWeakTable<Thing, Sender> sources = new();

    internal static void Record(Thing pack, Faction sender)
    {
        if (pack != null && pack.def == ThingDefOf.Wastepack && PlayerRelations.Player(sender))
            sources.GetOrCreateValue(pack).faction = sender;
    }

    internal static Faction Owner(Thing pack) =>
        pack != null && sources.TryGetValue(pack, out var saved) ? saved.faction : null;

    static void Postfix(CompDissolution __instance)
    {
        var pack = __instance.parent;
        if (Scribe.mode == LoadSaveMode.Saving && !sources.TryGetValue(pack, out _)) return;
        Scribe_References.Look(ref sources.GetOrCreateValue(pack).faction, "mpWasteSource");
    }
}

[HarmonyPatch]
static class WasteCarrier
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(Pawn_CarryTracker)).Where(m => m.Name == nameof(Pawn_CarryTracker.TryStartCarry));

    static void Postfix(Pawn_CarryTracker __instance, Thing item)
    {
        if (item.def == ThingDefOf.Wastepack && PlayerRelations.Active)
            WasteSource.Record(__instance.CarriedThing, __instance.pawn.Faction);
    }
}

[HarmonyPatch(typeof(Native), nameof(Native.DoDissolutionEffectMap))]
static class WasteOnMap
{
    static void Prefix(out int __state) => __state = Native.pendingGoodwillEvents.Count;
    static void Postfix(Native __instance, int __state) => WasteGoodwill.Capture(__state, __instance.parent);
}

[HarmonyPatch(typeof(Native), nameof(Native.DoDissolutionEffectWorld))]
static class WasteInTransit
{
    [ThreadStatic] internal static Thing pack;
    static void Prefix(Native __instance, out Thing __state)
    {
        __state = pack;
        pack = __instance.parent;
    }

    static void Finalizer(Thing __state) => pack = __state;
}

[HarmonyPatch(typeof(Native), nameof(Native.AddWorldDissolutionEvent))]
static class WasteOnWorld
{
    static void Prefix(out int __state) => __state = Native.pendingGoodwillEvents.Count;
    static void Postfix(int __state) => WasteGoodwill.Capture(__state, WasteInTransit.pack);
}

[HarmonyPatch(typeof(ThingWithComps), nameof(ThingWithComps.CanStackWith))]
static class WasteStack
{
    internal static void Postfix(ThingWithComps __instance, Thing other, ref bool __result)
    {
        if (__result && PlayerRelations.Active && __instance.def == ThingDefOf.Wastepack)
            __result = WasteSource.Owner(__instance) == WasteSource.Owner(other);
    }
}

[HarmonyPatch(typeof(ThingWithComps), nameof(ThingWithComps.SplitOff))]
static class WasteSplit
{
    internal static void Postfix(ThingWithComps __instance, Thing __result)
    {
        if (PlayerRelations.Active && __instance.def == ThingDefOf.Wastepack && __result != __instance)
            WasteSource.Record(__result, WasteSource.Owner(__instance));
    }
}
