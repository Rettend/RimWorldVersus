using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client
{
    [HarmonyPatch(typeof(Building_Door), nameof(Building_Door.PawnCanOpen))]
    static class AlliedDoors
    {
        internal static bool Allowed(Building_Door door, Faction faction) =>
            faction.RelationKindWith(door.Faction) == FactionRelationKind.Ally &&
            (door.compForbiddable == null || door.Map.MpComp().GetCustomFactionData(door.Faction).unforbidden.Contains(door));

        internal static bool ClosedToAlly(Building_Door door, Faction faction) =>
            faction.RelationKindWith(door.Faction) == FactionRelationKind.Ally && !Allowed(door, faction);

        sealed class Exit { internal int mapId = -1, hostId = -1; }
        static readonly ConditionalWeakTable<Pawn, Exit> exits = new();

        internal static void Recovered(Pawn pawn)
        {
            if (!PlayerRelations.Active || !pawn.Spawned || !pawn.RaceProps.Humanlike || pawn.IsPrisoner || pawn.IsSlave)
                return;
            var host = pawn.HostFaction ?? pawn.CurrentBed()?.Faction;
            if (!PlayerRelations.Pair(pawn.Faction, host) || pawn.GetRoom()?.TouchesMapEdge != false) return;
            var exit = exits.GetOrCreateValue(pawn);
            exit.mapId = pawn.Map.uniqueID;
            exit.hostId = host.loadID;
            ReachabilityUtility.ClearCacheFor(pawn);
        }

        internal static void CheckExit(Pawn pawn)
        {
            if (exits.TryGetValue(pawn, out var exit) && (!pawn.Spawned || pawn.Map.uniqueID != exit.mapId ||
                pawn.IsPrisoner || pawn.IsSlave || pawn.GetRoom()?.TouchesMapEdge == true))
            {
                exits.Remove(pawn);
                ReachabilityUtility.ClearCacheFor(pawn);
            }
        }

        internal static void Expose(Pawn pawn)
        {
            int id = exits.TryGetValue(pawn, out var exit) ? exit.mapId : -1;
            int host = exit?.hostId ?? -1;
            Scribe_Values.Look(ref id, "mpRecoveryMap", -1);
            Scribe_Values.Look(ref host, "mpRecoveryHost", -1);
            if (Scribe.mode == LoadSaveMode.LoadingVars && id >= 0 && host >= 0)
            {
                exit = exits.GetOrCreateValue(pawn);
                exit.mapId = id;
                exit.hostId = host;
            }
        }

        internal static bool NativePassage(Building_Door door, Pawn pawn) =>
            !door.CheckFaction || door.Map.Parent?.doorsAlwaysOpenForPlayerPawns == true && pawn.Faction == Faction.OfPlayer ||
            pawn.guest?.Released == true || pawn.CanOpenAnyDoor || PrisonBreakUtility.IsPrisonBreaking(pawn) ||
            SlaveRebellionUtility.IsRebelling(pawn) ||
            (!pawn.IsPrisoner && !pawn.IsSlave && (pawn.HostFaction == door.Faction ||
                exits.TryGetValue(pawn, out var exit) && exit.mapId == door.Map.uniqueID && exit.hostId == door.Faction.loadID) &&
                !pawn.Faction.HostileTo(door.Faction));

        static void Postfix(Building_Door __instance, Pawn p, ref bool __result)
        {
            if (__result && __instance.Spawned && PlayerRelations.Pair(__instance.Faction, p.Faction) &&
                !NativePassage(__instance, p))
                __result = Allowed(__instance, p.Faction);
        }
    }

    [HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.Notify_PawnUndowned))]
    static class RecoveryExit
    {
        static void Postfix(Pawn ___pawn) => AlliedDoors.Recovered(___pawn);
    }

    [HarmonyPatch(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.ExposeData))]
    static class SaveRecoveryExit
    {
        static void Postfix(Pawn ___pawn)
        {
            if (Multiplayer.Client != null) AlliedDoors.Expose(___pawn);
        }
    }

    [HarmonyPatch(typeof(ForbidUtility), nameof(ForbidUtility.IsForbiddenToPass))]
    static class DoorPassage
    {
        static void Postfix(Building_Door t, Pawn pawn, ref bool __result)
        {
            if (__result && t.Spawned && PlayerRelations.Pair(t.Faction, pawn.Faction) && AlliedDoors.NativePassage(t, pawn))
                __result = false;
        }
    }

    // todo handle conversion to singleplayer

    [HarmonyPatch(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden),
    typeof(Thing), typeof(Faction))]
    static class IsForbiddenPatch
    {
        static bool Prefix(Thing t, Faction faction, ref bool __result)
        {
            if (Multiplayer.Client == null || faction == null || !faction.IsPlayer) return true;  // singleplayer: run vanilla

            ThingWithComps thingWithComps = t as ThingWithComps;
            if (thingWithComps == null)
            {
                __result = false;
                return false;
            }
            CompForbiddable compForbiddable = thingWithComps.compForbiddable;

            if(compForbiddable == null) {
                __result = false;
                return false;
            }

            if(!t.Spawned)
            {
                __result = false;
                return false;
            }

            if (t is Building_Door door && PlayerRelations.Pair(door.Faction, faction))
            {
                __result = !AlliedDoors.Allowed(door, faction);
                return false;
            }

            if (t is Building && PlayerRelations.Allied(faction, t.Faction))
                faction = t.Faction;
            __result = !t.Map.MpComp().GetCustomFactionData(faction).unforbidden.Contains(t);  // use faction-specific data directly
            return false;  // skip vanilla
        }

    }

    [HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.Forbidden), MethodType.Getter)]
    static class GetForbidPatch
    {
        static void Postfix(Thing ___parent, ref bool __result)
        {
            if (Multiplayer.Client == null) return;

            if (___parent.Spawned)
                __result = !___parent.Map.MpComp().GetCurrentCustomFactionData().unforbidden.Contains(___parent);
            else
                __result = false; // Keeping track of unspawned things is more difficult, just say it's not forbidden
        }
    }

    [HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.Forbidden), MethodType.Setter)]
    static class SetForbidPatch
    {
        static void Prefix(CompForbiddable __instance, Thing ___parent, bool value)
        {
            if (Multiplayer.Client == null) return;
            if (Multiplayer.InInterface) return; // Will get synced

            bool changed = false;

            if (Multiplayer.Client != null && ___parent.Spawned)
            {
                changed = AlliedItems.Set(___parent.Map, ___parent, !value);
            }

            // After the prefix the method early returns if (value == forbiddenInt)
            // Setting forbiddenInt to !value forces an update (prevents the early return)
            __instance.forbiddenInt = changed ? !value : value;
        }
    }

    [HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.UpdateOverlayHandle))]
    static class ForbiddablePostDrawPatch
    {
        [HarmonyPriority(MpPriority.MpFirst)]
        static void Prefix(CompForbiddable __instance, ref bool __state)
        {
            __state = __instance.forbiddenInt;
            if (Multiplayer.Client != null && Multiplayer.RealPlayerFaction is { } viewer)
            {
                var thing = __instance.parent;
                __instance.forbiddenInt = thing.Spawned && (thing is Building && PlayerRelations.Pair(thing.Faction, viewer)
                    ? thing is Building_Door door && AlliedDoors.ClosedToAlly(door, viewer)
                    : !thing.Map.MpComp().GetCustomFactionData(viewer).unforbidden.Contains(thing));
            }
        }

        [HarmonyPriority(MpPriority.MpLast)]
        static void Finalizer(CompForbiddable __instance, bool __state)
        {
            __instance.forbiddenInt = __state;
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.SpawnSetup))]
    static class ThingSpawnSetForbidden
    {
        static void Prefix(Thing __instance, Map map, bool respawningAfterLoad)
        {
            if (respawningAfterLoad) return;
            if (Multiplayer.Client == null) return;

            if (ThingContext.stack.Any(p => p.Item1?.def == ThingDefOf.ActiveDropPod)) return;

            if (__instance is ThingWithComps t && t.GetComp<CompForbiddable>() != null && !t.GetComp<CompForbiddable>().forbiddenInt)
                AlliedItems.Set(map, __instance, true);
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.DeSpawn))]
    static class ThingDespawnUnsetForbidden
    {
        static void Prefix(Thing __instance)
        {
            if (Multiplayer.Client == null) return;
            if (__instance is ThingWithComps { compForbiddable: { } comp })
                comp.forbiddenInt = ForbiddenForEveryone(__instance);
            __instance.Map.MpComp().Notify_ThingDespawned(__instance);
        }

        // forbiddenInt holds whichever colony changed it last, so it can't be carried along as is.
        internal static bool ForbiddenForEveryone(Thing thing)
        {
            foreach (var data in thing.Map.MpComp().Permissions)
                if (data.unforbidden.Contains(thing)) return false;
            return true;
        }
    }

    [HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.PostSplitOff))]
    static class SplitOffForbidden
    {
        static bool Prefix(Thing ___parent, Thing piece)
        {
            if (Multiplayer.Client == null || !___parent.Spawned) return true;
            piece.SetForbidden(ThingDespawnUnsetForbidden.ForbiddenForEveryone(___parent));
            return false;
        }
    }
}
