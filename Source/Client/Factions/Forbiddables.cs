using System.Linq;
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

        static void Postfix(Building_Door __instance, Pawn p, ref bool __result)
        {
            if (__result && __instance.Spawned && PlayerRelations.Pair(__instance.Faction, p.Faction))
                __result = Allowed(__instance, p.Faction);
        }
    }

    // todo handle conversion to singleplayer and PostSplitOff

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
                var set = ___parent.Map.MpComp().GetCurrentCustomFactionData().unforbidden;
                changed = value ? set.Remove(___parent) : set.Add(___parent);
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
            FactionContext.Push(Multiplayer.RealPlayerFaction);
            __state = __instance.forbiddenInt;
            __instance.forbiddenInt = __instance.Forbidden;
        }

        [HarmonyPriority(MpPriority.MpLast)]
        static void Finalizer(CompForbiddable __instance, bool __state)
        {
            __instance.forbiddenInt = __state;
            FactionContext.Pop();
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
                map.MpComp().GetCurrentCustomFactionData().unforbidden.Add(__instance);
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.DeSpawn))]
    static class ThingDespawnUnsetForbidden
    {
        static void Prefix(Thing __instance)
        {
            if (Multiplayer.Client == null) return;
            __instance.Map.MpComp().Notify_ThingDespawned(__instance);
        }
    }
}
