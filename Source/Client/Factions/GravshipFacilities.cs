using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

static class GravshipFacilities
{
    internal static bool Active => PlayerRelations.Active && Multiplayer.game.worldComp is { } world &&
        world.factionData.Count > (world.spectatorFaction == null ? 1 : 2);

    internal static bool Matches(Building_GravEngine engine, Thing facility) =>
        ColonyGravEngine.Owner(engine) is { } owner && owner == facility.Faction;

    [HarmonyPatch(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.CanLinkTo))]
    static class FacilityLink
    {
        static bool Prefix(CompAffectedByFacilities __instance, Thing facility) =>
            __instance.parent is not Building_GravEngine engine || !Active || Matches(engine, facility);
    }

    // The engine's candidate iterator counts maxSimultaneous before calling CanLinkTo.
    [HarmonyPatch(typeof(CompAffectedByFacilities), "LinkToNearbyFacilities")]
    static class Linking
    {
        [ThreadStatic] internal static Building_GravEngine engine;

        static void Prefix(CompAffectedByFacilities __instance, out Building_GravEngine __state)
        {
            __state = engine;
            engine = __instance.parent as Building_GravEngine;
        }

        static void Finalizer(Building_GravEngine __state) => engine = __state;
    }

    [HarmonyPatch(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.CanPotentiallyLinkTo_Static),
        [typeof(Thing), typeof(ThingDef), typeof(IntVec3), typeof(Rot4), typeof(Map)])]
    static class Candidate
    {
        static bool Prefix(Thing facility, ThingDef myDef)
        {
            if (!Active) return true;
            if (Linking.engine is { } engine && engine.def == myDef) return Matches(engine, facility);
            return myDef != ThingDefOf.GravEngine || facility.Faction == Faction.OfPlayerSilentFail;
        }
    }

    [HarmonyPatch(typeof(CompGravshipFacility), nameof(CompGravshipFacility.CanBeActive), MethodType.Getter)]
    static class Activity
    {
        static bool Prefix(CompGravshipFacility __instance, ref bool __result)
        {
            if (!Active) return true;
            __result = Connected(__instance);
            return false;
        }

        static bool Connected(CompGravshipFacility facility)
        {
            var parent = facility.parent;
            if (!ModsConfig.OdysseyActive || !parent.Spawned || parent.TryGetComp<CompPowerTrader>() is { PowerOn: false })
                return false;
            foreach (var building in facility.LinkedBuildings)
            {
                if (building is not Building_GravEngine engine || !Matches(engine, parent) ||
                    !parent.Position.InHorDistOf(engine.Position, facility.Props.maxDistance)) continue;
                if (facility.Props.onlyRequiresLooseConnection && engine.LooselyConnectedToGravEngine(parent) ||
                    engine.OnValidSubstructure(parent)) return true;
            }
            return false;
        }
    }

    internal static void Rebuild(Map map)
    {
        if (!Active || !ModsConfig.OdysseyActive) return;
        ColonyGravEngine.Clear();
        var engines = map.listerThings.ThingsOfDef(ThingDefOf.GravEngine);
        // LinkAdded only sets the console's engine when the old link is already gone.
        foreach (var thing in engines)
            if (thing is Building_GravEngine old) old.AffectedByFacilities.UnlinkAll();
        foreach (var thing in engines)
        {
            if (thing is not Building_GravEngine engine) continue;
            engine.AffectedByFacilities.Notify_ThingChanged();
            engine.ForceSubstructureDirty();
            StatDefOf.GravshipRange.Worker.ClearCacheForThing(engine);
            StatDefOf.SubstructureSupport.Worker.ClearCacheForThing(engine);
        }
    }

    [HarmonyPatch(typeof(PlayerRelations), nameof(PlayerRelations.Arrived))]
    static class Joined
    {
        static void Postfix()
        {
            if (Active)
                foreach (var map in Find.Maps) Rebuild(map);
        }
    }

    [HarmonyPatch(typeof(MapComponentUtility), nameof(MapComponentUtility.FinalizeInit))]
    static class Loaded
    {
        static void Postfix(Map map) => Rebuild(map);
    }

    [HarmonyPatch(typeof(Building), nameof(Building.SetFaction))]
    static class Claimed
    {
        static void Postfix(Building __instance)
        {
            if (!Active || !__instance.Spawned) return;
            if (__instance is Building_GravEngine || __instance.TryGetComp<CompGravshipFacility>() != null)
                Rebuild(__instance.Map);
            if (__instance.TryGetComp<CompShipLandingBeacon>() is { } beacon)
            {
                while (beacon.LandingAreas.Count > 0) beacon.RemoveArea(beacon.LandingAreas[0]);
                beacon.EstablishConnections();
            }
        }
    }

    [HarmonyPatch]
    static class Moved
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Building_GravEngine), nameof(Building_GravEngine.SpawnSetup));
            yield return AccessTools.Method(typeof(Building_GravEngine), nameof(Building_GravEngine.DeSpawn));
        }

        static void Postfix()
        {
            if (Active) ColonyGravEngine.Clear();
        }
    }

    [HarmonyPatch(typeof(CompShipLandingBeacon), nameof(CompShipLandingBeacon.TryAddArea))]
    static class Beacon
    {
        static bool Prefix(CompShipLandingBeacon __instance, ShipLandingArea newArea)
        {
            if (!Active) return true;
            foreach (var beacon in newArea.beacons)
                if (beacon.parent.Faction != __instance.parent.Faction) return false;
            return true;
        }
    }

    // Flood fills can run while a different colony is selected. Placement has no engine.
    [HarmonyPatch]
    static class Footprint
    {
        [ThreadStatic] internal static Building_GravEngine current;

        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.GetConnectedSubstructure));
            yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.PreLaunchConfirmation));
        }

        static void Prefix(Building_GravEngine engine, out Building_GravEngine __state)
        {
            __state = current;
            current = engine;
        }

        static void Finalizer(Building_GravEngine __state) => current = __state;
    }

    [HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.InsideFootprint))]
    static class Inside
    {
        static bool InScope(Thing maker)
        {
            if (!maker.Spawned) return false;
            if (!Active) return true;
            var engine = Footprint.current;
            if (engine == null) return VisibleTo(maker, Faction.OfPlayerSilentFail);
            return maker is Building_GravEngine ? maker == engine : Matches(engine, maker);
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Replace(instructions, AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Spawned)),
                AccessTools.Method(typeof(Inside), nameof(InScope)));
    }

    static bool VisibleTo(Thing thing, Faction faction) => thing is Building_GravEngine engine
        ? ColonyGravEngine.Owner(engine) == faction : thing.Faction == faction;

    static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> instructions, MethodInfo from, MethodInfo to)
    {
        bool found = false;
        foreach (var code in instructions)
        {
            if (code.Calls(from))
            {
                found = true;
                code.opcode = OpCodes.Call;
                code.operand = to;
            }
            yield return code;
        }
        if (!found) throw new InvalidOperationException($"Missing gravship call to {from.Name}");
    }

    [HarmonyPatch(typeof(SubstructureGrid), "CellBoolDrawerGetExtraColorInt")]
    static class Overlay
    {
        static bool Connected(Building_GravEngine engine, IntVec3 cell) =>
            (!Active || VisibleTo(engine, Faction.OfPlayerSilentFail)) && engine.ValidSubstructureAt(cell);

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Replace(instructions, AccessTools.Method(typeof(Building_GravEngine), nameof(Building_GravEngine.ValidSubstructureAt)),
                AccessTools.Method(typeof(Overlay), nameof(Connected)));
    }

    [HarmonyPatch(typeof(CompGravshipFacility), nameof(CompGravshipFacility.CompInspectStringExtra))]
    static class Inspect
    {
        static IEnumerable<Building_GravEngine> Own(IEnumerable<Building_GravEngine> engines, CompGravshipFacility facility)
        {
            if (!Active) return engines;
            return engines.Where(engine => Matches(engine, facility.parent));
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                yield return code;
                if (code.operand is MethodInfo { Name: nameof(ListerBuildings.AllBuildingsColonistOfClass) })
                {
                    yield return CodeInstruction.LoadArgument(0);
                    yield return CodeInstruction.Call(typeof(Inspect), nameof(Own));
                }
            }
        }
    }

    [HarmonyPatch(typeof(QuestPart_SubquestGenerator_Gravcores), "CanGenerateSubquest", MethodType.Getter)]
    static class Gravcores
    {
        static void Postfix(QuestPart_SubquestGenerator_Gravcores __instance, ref bool __result)
        {
            if (!__result || !Active || __instance.quest == null || !__instance.quest.TryGetPlayerFaction(out var owner)) return;
            foreach (var map in Find.Maps)
                foreach (var thing in map.listerThings.ThingsOfDef(ThingDefOf.GravEngine))
                    if (thing is Building_GravEngine engine && ColonyGravEngine.Owner(engine) == owner) return;
            __result = false;
        }
    }

    [HarmonyPatch(typeof(PlaceWorker_BuildingsValidOverSubstructure), nameof(PlaceWorker_BuildingsValidOverSubstructure.AllowsPlacing))]
    static class UnderEngine
    {
        static bool Prefix(IntVec3 loc, Map map, ref AcceptanceReport __result)
        {
            if (!Active || !ModsConfig.OdysseyActive || !ColonyGravEngine.Scoped) return true;
            foreach (var thing in loc.GetThingList(map))
                if (thing is Building_GravEngine engine && !VisibleTo(engine, Faction.OfPlayer))
                {
                    __result = "MessageSubstructureBlocked".Translate();
                    return false;
                }
            return true;
        }
    }

    [HarmonyPatch]
    static class Placement
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(Alert_ShuttleLandingBeaconUnusable), "Targets");
            yield return AccessTools.Method(typeof(PlaceWorker_InRangeOfGravEngine), nameof(PlaceWorker_InRangeOfGravEngine.DrawGhost));
            yield return AccessTools.Method(typeof(PlaceWorker_InRangeOfGravEngine), nameof(PlaceWorker_InRangeOfGravEngine.AllowsPlacing));
            yield return AccessTools.Method(typeof(SubstructureGrid), nameof(SubstructureGrid.DrawSubstructureFootprint));
            yield return AccessTools.Method(typeof(SubstructureGrid), nameof(SubstructureGrid.DrawSubstructureCountOnGUI));
            yield return AccessTools.Method(typeof(CompFacility), nameof(CompFacility.DrawLinesToPotentialThingsToLinkTo));
            yield return AccessTools.Method(typeof(CompFacility), nameof(CompFacility.DrawPlaceMouseAttachmentsToPotentialThingsToLinkTo));
        }

        static List<Thing> Visible(ListerThings lister, ThingDef def)
        {
            var things = lister.ThingsOfDef(def);
            if (def != ThingDefOf.GravEngine && def != ThingDefOf.ShipLandingBeacon || !Active || !ColonyGravEngine.Scoped)
                return things;
            var owner = Faction.OfPlayer;
            List<Thing> filtered = null;
            for (int i = 0; i < things.Count; i++)
            {
                if (VisibleTo(things[i], owner))
                    filtered?.Add(things[i]);
                else
                    filtered ??= things.GetRange(0, i);
            }
            return filtered ?? things;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Replace(instructions, AccessTools.Method(typeof(ListerThings), nameof(ListerThings.ThingsOfDef)),
                AccessTools.Method(typeof(Placement), nameof(Visible)));
    }
}
