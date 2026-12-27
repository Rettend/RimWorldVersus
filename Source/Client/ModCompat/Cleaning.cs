using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Cleaning
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "CleaningAreaRelaunched.";
        const string util = root + "CleaningAreaRelaunched_Util";
        const string settings = root + "CleaningAreaRelaunched_Settings";
        const string lister = root + "Patch_ListerFilthInCleaningArea+Patch_ListerFilthInHomeArea_";
        var plan = new ModPatches(assembly, typeof(Cleaning));
        plan.Add(settings, "set_useModCleanArea", "Void(Boolean)", prefix: nameof(SinglePlayer));
        plan.Add(settings, "get_useModCleanArea", "Boolean()", prefix: nameof(SinglePlayer));
        plan.Add(util, "ToggleInternalArea", "static Void(Boolean)", prefix: nameof(SinglePlayer));
        plan.Add(root + "CleaningAreaRelaunched_MapComponent", "FinalizeInit", "Void()", prefix: nameof(SinglePlayer));
        foreach (var tool in new[] { "Clear", "Expand" })
            plan.Add(root + "Designator_AreaClean" + tool, "get_Visible", "Boolean()", prefix: nameof(SinglePlayer));
        plan.Add(root + "Designator_AreaClean", "DesignateSingleCell", "Void(IntVec3)", prefix: nameof(SinglePlayer));
        plan.Add(root + "Patch_Gravship+Patch_Gravship_CopyAreas", "Postfix",
            "static Void(Gravship,Map,IntVec3,HashSet`1)", prefix: nameof(SinglePlayer));
        plan.Add(root + "Patch_GravshipPlacementUtility+Patch_GravshipPlacementUtility_CopyAreasIntoMap", "Postfix",
            "static Void(Gravship,Map,IntVec3)", prefix: nameof(SinglePlayer));
        plan.Add(util, "GetCleanArea", "static Area(Map)", prefix: nameof(Get));
        plan.Add(util, "GetSelectedCleanArea", "static Area(Map)", prefix: nameof(Get));
        plan.Add(util, "SetCleanArea", "static Void(Map,Area)", prefix: nameof(Select));
        plan.sync = AccessTools.Method(typeof(Cleaning), nameof(SetCleaningArea));

        plan.Add(lister + "RebuildAll", "Prefix", "static Boolean(ListerFilthInHomeArea)", prefix: nameof(Rebuild));
        plan.Add(lister + "NotifyFilthSpawned", "Prefix", "static Boolean(ListerFilthInHomeArea,Filth)", prefix: nameof(Spawn));
        plan.Method(lister + "NotifyHomeAreaChanged", "Prefix", "static Boolean(ListerFilthInHomeArea,IntVec3)");
        plan.Add(root + "Patch_Area+Patch_Area_Set", "Postfix", "static Void(Area,IntVec3,Boolean)", prefix: nameof(Paint));
        plan.Native(typeof(ListerFilthInHomeArea), nameof(ListerFilthInHomeArea.Notify_FilthDespawned), prefix: nameof(Despawn));
        plan.Native(typeof(AreaManager), nameof(AreaManager.Remove), postfix: nameof(Removed));
        plan.Native(typeof(Area), nameof(Area.Invert), postfix: nameof(Changed));
        plan.Native(typeof(Area), nameof(Area.Clear), postfix: nameof(Changed));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static FactionMapData Installed(Map map)
    {
        if (map?.MpComp() is not { } comp) return null;
        foreach (var pair in comp.factionData)
            if (pair.Value.areaManager == map.areaManager && pair.Value.listerFilthInHomeArea == map.listerFilthInHomeArea)
                return pair.Value;
        return null;
    }

    private static Area FindArea(AreaManager manager, int id)
    {
        if (id == -1) return manager.Home;
        foreach (var area in manager.AllAreas)
            if (area.ID == id && area.AssignableAsAllowed()) return area;
        return null;
    }

    private static Area Selected(FactionMapData data) =>
        FindArea(data.areaManager, data.cleaningAreaId) ?? data.areaManager.Home;

    private static bool Get(Map __0, ref Area __result)
    {
        if (SinglePlayer()) return true;
        __result = Installed(__0) is { } data ? Selected(data) : __0?.areaManager?.Home;
        return false;
    }

    private static bool Select(Map __0, Area __1)
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync && __1 != null && Installed(__0) is { } data &&
            FindArea(data.areaManager, __1.ID) == __1)
            SetCleaningArea(__0, __1 is Area_Home ? -1 : __1.ID);
        return false;
    }

    private static void SetCleaningArea(Map map, int id)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || Installed(map) is not { } data || data.factionId != actor.loadID ||
            data.cleaningAreaId == id || FindArea(data.areaManager, id) == null) return;
        data.cleaningAreaId = id;
        Refill(data);
    }

    private static void Removed(AreaManager __instance, Area __0)
    {
        if (SinglePlayer() || __0 == null || Installed(__instance.map) is not { } data ||
            data.areaManager != __instance || data.cleaningAreaId != __0.ID || __instance.AllAreas.Contains(__0)) return;
        data.cleaningAreaId = -1;
        Refill(data);
    }

    private static void Changed(Area __instance)
    {
        if (!SinglePlayer() && !Multiplayer.InInterface && Installed(__instance.Map) is { } data && Selected(data) == __instance)
            Refill(data);
    }

    private static bool Rebuild(ListerFilthInHomeArea __0)
    {
        if (SinglePlayer()) return true;
        if (Installed(__0.map) is { } data && data.listerFilthInHomeArea == __0) Refill(data);
        return false;
    }

    private static readonly IComparer<Thing> byId = Comparer<Thing>.Create((a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber));

    private static void Refill(FactionMapData data)
    {
        var area = Selected(data);
        if (area == null) return;
        if (area is Area_Home) data.cleaningAreaId = -1;
        var list = data.listerFilthInHomeArea.FilthInHomeArea;
        list.Clear();
        foreach (var thing in data.map.listerThings.ThingsInGroup(ThingRequestGroup.Filth))
            if (thing is Filth && area[thing.Position]) list.Add(thing);
        list.Sort(byId);
    }

    private static void Update(List<Thing> list, Thing filth, bool include)
    {
        int i = list.BinarySearch(filth, byId);
        if (include && i < 0) list.Insert(~i, filth);
        if (!include && i >= 0) list.RemoveAt(i);
    }

    private static bool Paint(Area __0, IntVec3 __1, bool __2)
    {
        if (SinglePlayer()) return true;
        if (Installed(__0.Map) is { } data && Selected(data) == __0)
            foreach (var thing in __1.GetThingList(__0.Map))
                if (thing is Filth) Update(data.listerFilthInHomeArea.FilthInHomeArea, thing, __2);
        return false;
    }

    private static bool Spawn(ListerFilthInHomeArea __0, Filth __1)
    {
        if (SinglePlayer()) return true;
        if (Installed(__0.map) is { } data && data.listerFilthInHomeArea == __0 && Selected(data)?[__1.Position] == true)
            Update(__0.FilthInHomeArea, __1, true);
        return false;
    }

    private static bool Despawn(ListerFilthInHomeArea __instance, Filth __0)
    {
        if (SinglePlayer() || __instance.map.MpComp() is not { } comp) return true;
        foreach (var pair in comp.factionData)
            Update(pair.Value.listerFilthInHomeArea.FilthInHomeArea, __0, false);
        return false;
    }
}