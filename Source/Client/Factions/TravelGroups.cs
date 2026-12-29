using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class TravelGroup : IExposable
{
    internal readonly TravelParty<Caravan> party = new();
    internal List<Caravan> Members => party.members;
    internal Caravan Leader => party.Leader;

    public void ExposeData() => Scribe_Collections.Look(ref party.members, "members", LookMode.Reference);
}

public sealed class TravelGroups(World world) : WorldComponent(world)
{
    List<TravelGroup> groups = [];

    static readonly ConditionalWeakTable<Caravan, TravelGroup> membership = new();
    static TravelGroups Current => Find.World.GetComponent<TravelGroups>();

    internal static TravelGroup Of(Caravan caravan)
    {
        return caravan != null && membership.TryGetValue(caravan, out var group) && PlayerRelations.Active ? group : null;
    }

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref groups, "versusTravelGroups", LookMode.Deep);
        groups ??= [];
        if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
        var restored = new HashSet<Caravan>();
        foreach (var group in groups)
        {
            group.Members.RemoveAll(c => c == null || !restored.Add(c));
            if (group.Members.Count < 2)
            {
                restored.ExceptWith(group.Members);
                continue;
            }
            foreach (var member in group.Members)
            {
                membership.Remove(member);
                membership.Add(member, group);
            }
        }
        groups.RemoveAll(g => g.Members.Count < 2);
    }

    internal static bool CanFollow(Caravan caravan, Caravan target) =>
        caravan is { Spawned: true, Shuttle: null } && target is { Spawned: true, Shuttle: null } &&
        target.pather.ArrivalAction is not JoinCaravan && PlayerRelations.Allied(caravan.Faction, target.Faction) &&
        (Of(target) is not { } group || !group.Members.Contains(caravan) &&
            group.Members.All(c => c.Faction == caravan.Faction || PlayerRelations.Allied(caravan.Faction, c.Faction)));

    internal static void Follow(Caravan caravan, Caravan target)
    {
        if (caravan == null || caravan.Faction != TickPatch.currentExecutingCmdFaction || !CanFollow(caravan, target)) return;
        Leave(caravan);
        Approach(caravan, target);
    }

    internal static void Approach(Caravan caravan, Caravan target)
    {
        if (Of(caravan) != null || !CanFollow(caravan, target)) return;
        if (caravan.Tile != target.Tile)
        {
            caravan.pather.StartPath(target.Tile, new JoinCaravan { target = target });
            return;
        }

        caravan.pather.StopDead();
        caravan.autoJoinable = false;
        var group = Of(target);
        if (group == null)
        {
            group = new TravelGroup();
            group.Members.Add(target);
            membership.Add(target, group);
            Current.groups.Add(group);
        }
        group.Members.Add(caravan);
        membership.Add(caravan, group);
        var path = group.Leader.pather;
        if (path.Moving && path.nextTile != group.Leader.Tile && path.nextTileCostLeft > 0)
        {
            int cost = Caravan_PathFollower.CostToMove(group.Leader, group.Leader.Tile, path.nextTile);
            path.nextTileCostLeft *= cost / path.nextTileCostTotal;
            path.nextTileCostTotal = cost;
        }
    }

    internal static void Alone(Caravan caravan)
    {
        if (caravan?.Spawned != true || caravan.Faction != TickPatch.currentExecutingCmdFaction) return;
        if (caravan.pather.ArrivalAction is JoinCaravan) caravan.pather.StopDead();
        Leave(caravan);
    }

    internal static void Vacated(int factionId)
    {
        if (!PlayerRelations.Active) return;
        foreach (var caravan in Find.WorldObjects.Caravans)
        {
            bool leaving = caravan.Faction?.loadID == factionId;
            if (caravan.pather.ArrivalAction is JoinCaravan join && (leaving || join.target?.Faction?.loadID == factionId))
                caravan.pather.StopDead();
            if (leaving) Leave(caravan);
        }
    }

    internal void CheckAlliances(Faction leaver)
    {
        if (!PlayerRelations.Active) return;
        foreach (var group in groups.ToArray())
        {
            foreach (var member in group.Members.ToArray())
                if (member.Faction == leaver || !member.Spawned || !PlayerRelations.Participating(member.Faction))
                    Leave(member);
            foreach (var member in group.Members.Skip(1).ToArray())
                if (group.Leader.Faction != member.Faction && !PlayerRelations.Allied(group.Leader.Faction, member.Faction))
                    Leave(member);
        }
    }

    internal static void Leave(Caravan caravan)
    {
        if (Of(caravan) is not { } group) return;
        membership.Remove(caravan);
        if (group.Members.Count == 2)
            foreach (var member in group.Members) membership.Remove(member);
        group.party.Leave(caravan);
        if (group.Leader == null) Current.groups.Remove(group);
    }
}

internal sealed class JoinCaravan : CaravanArrivalAction
{
    internal Caravan target;
    public override string Label => "MpVersusTravelWith".Translate(target?.Label ?? "");
    public override string ReportString => Label;
    public override void ExposeData() => Scribe_References.Look(ref target, "target");
    public override FloatMenuAcceptanceReport StillValid(Caravan caravan, PlanetTile destinationTile) =>
        Scribe.mode == LoadSaveMode.PostLoadInit || TravelGroups.CanFollow(caravan, target);
    public override void Arrived(Caravan caravan) => TravelGroups.Approach(caravan, target);
}

[HarmonyPatch(typeof(Caravan_PathFollower), nameof(Caravan_PathFollower.PatherTickInterval))]
static class TravelMovement
{
    static bool Prefix(Caravan_PathFollower __instance)
    {
        var caravan = __instance.caravan;
        if (__instance.ArrivalAction is JoinCaravan { target: { Spawned: true } target } &&
            !__instance.Paused && target.Tile != __instance.Destination && TravelGroups.CanFollow(caravan, target))
            TravelGroups.Approach(caravan, target);

        if (TravelGroups.Of(caravan) is not { } group) return true;
        if (caravan.Shuttle != null)
        {
            TravelGroups.Leave(caravan);
            return true;
        }
        if (group.Leader != caravan || TravelEncounter.Waiting(group)) return false;
        foreach (var companion in group.Members)
            if (companion != caravan && companion.CantMove) return false;
        return true;
    }
}

[HarmonyPatch(typeof(Caravan), nameof(Caravan.TicksPerMove), MethodType.Getter)]
static class TravelPace
{
    static void Postfix(Caravan __instance, ref int __result)
    {
        if (TravelGroups.Of(__instance) is { } group)
            __result = group.party.Pace(c => CaravanTicksPerMoveUtility.GetTicksPerMove(c));
    }
}

[HarmonyPatch(typeof(WorldObject), nameof(WorldObject.Tile), MethodType.Setter)]
static class TravelStep
{
    static void Postfix(WorldObject __instance)
    {
        if (__instance is not Caravan caravan || TravelGroups.Of(caravan) is not { } group || caravan != group.Leader) return;
        foreach (var member in group.Members)
        {
            if (member == caravan) continue;
            member.Tile = caravan.Tile;
            member.pather.nextTile = caravan.Tile;
        }
    }
}

[HarmonyPatch(typeof(Caravan_PathFollower), nameof(Caravan_PathFollower.MovingNow), MethodType.Getter)]
static class TravelRest
{
    static void Postfix(Caravan_PathFollower __instance, ref bool __result)
    {
        if (TravelGroups.Of(__instance.caravan) is not { } group) return;
        __result = group.Leader.pather.Moving && !TravelEncounter.Waiting(group);
        foreach (var member in group.Members)
            if (member.CantMove) __result = false;
    }
}

[HarmonyPatch(typeof(Caravan_PathFollower), nameof(Caravan_PathFollower.StartPath))]
static class TravelNewOrder
{
    static void Prefix(Caravan_PathFollower __instance)
    {
        if (Scribe.mode == LoadSaveMode.Inactive && TravelGroups.Of(__instance.caravan) is { } group &&
            group.Leader != __instance.caravan)
            TravelGroups.Leave(__instance.caravan);
    }
}

[HarmonyPatch(typeof(Caravan), nameof(Caravan.PostRemove))]
static class TravelDeparture
{
    static void Prefix(Caravan __instance) => TravelGroups.Leave(__instance);
}
