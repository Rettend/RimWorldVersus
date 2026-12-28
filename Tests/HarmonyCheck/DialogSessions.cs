using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using HarmonyLib;

internal static class DialogSessions
{
    static object lastProxy;
    static List<string> updates = new();
    static object Get(object obj, string name) => AccessTools.Field(obj.GetType(), name).GetValue(obj);
    static void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
    static void Require(bool ok, string action)
    {
        if (!ok) throw new Exception("Dialog sessions: " + action);
    }

    // Stand in for world generation, map pathfinding and the native inventory transfer.
    static bool Split(object __instance, ref bool __result)
    {
        lastProxy = __instance;
        __result = true;
        return false;
    }

    static bool Escorts(object __instance)
    {
        Require(!(bool)Get(__instance, "autoSelectTravelSupplies"), "escorts before supplies");
        updates.Add("escort");
        Set(((IList)Get(__instance, "transferables"))[0], "countToTransfer", 1);
        return false;
    }

    static bool Supplies(object __instance)
    {
        var items = (IList)Get(__instance, "transferables");
        Require((int)Get(items[0], "countToTransfer") == 1, "supplies include escort");
        updates.Add("supplies");
        Set(items[1], "countToTransfer", 3);
        return false;
    }

    internal static void Check(Assembly game, Assembly mp, object caravan, object own, object rival, Harmony harmony)
    {
        Type G(string name) => game.GetType(name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(G(name));
        object Call(string type, string name, params object[] args) =>
            AccessTools.Method(M(type), name).Invoke(null, args);
        object Invoke(object obj, string name, params object[] args) =>
            AccessTools.Method(obj.GetType(), name).Invoke(obj, args);
        object Static(Type type, string name) => AccessTools.Field(type, name).GetValue(null);
        IList ListOf(string type) => (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(G(type)));
        var state = Static(M("Multiplayer"), "game");
        var world = Get(state, "worldComp");
        var manager = Get(world, "sessionManager");
        var comp = ((IList)Get(state, "mapComps"))[0];
        var map = Get(comp, "map");
        AccessTools.Field(G("Verse.Prefs"), "data").SetValue(null, New("Verse.PrefsData"));
        var scribe = G("Verse.Scribe");
        var mode = AccessTools.Field(scribe, "mode");
        object Reload(object instance, object[] ctor, object reference = null, Action<object> prepare = null)
        {
            var xml = new XmlDocument();
            xml.LoadXml((string)Invoke(Static(scribe, "saver"), "DebugOutputFor", instance));
            var loader = Static(scribe, "loader");
            mode.SetValue(null, Enum.Parse(mode.FieldType, "LoadingVars"));
            if (reference != null) Invoke(Get(Get(loader, "crossRefs"), "loadedObjectDirectory"), "RegisterLoaded", reference);
            var read = AccessTools.Method(G("Verse.ScribeExtractor"), "SaveableFromNode").MakeGenericMethod(instance.GetType());
            var loaded = read.Invoke(null, [xml.DocumentElement, ctor]);
            Require(loaded != null, "Scribe load " + instance.GetType());
            prepare?.Invoke(loaded);
            Invoke(loader, "FinalizeLoading");
            return loaded;
        }

        HarmonyMethod Stub(string name) => new(typeof(DialogSessions), name) { priority = Priority.Last };
        var native = G("RimWorld.Dialog_FormCaravan");
        var changed = AccessTools.Method(native, "Notify_TransferablesChanged");
        harmony.Patch(changed, prefix: new HarmonyMethod(M("Persistent.CaravanDisplayCounts"), "Prefix"));
        harmony.Patch(changed, prefix: Stub(nameof(Escorts)));
        harmony.Patch(AccessTools.Method(native, "SelectApproximateBestTravelSupplies"), prefix: Stub(nameof(Supplies)));
        var drawing = AccessTools.Field(M("CaravanFormingProxy"), "drawing");
        foreach (bool open in new[] { false, true })
        {
            var session = Activator.CreateInstance(M("CaravanFormingSession"), [own, map]);
            var items = ListOf("RimWorld.TransferableOneWay");
            items.Add(New("RimWorld.TransferableOneWay"));
            items.Add(New("RimWorld.TransferableOneWay"));
            Set(session, "transferables", items);
            Set(session, "autoSelectTravelSupplies", true);
            updates.Clear();
            if (open)
            {
                var dialog = Invoke(session, "PrepareDummyDialog");
                drawing.SetValue(null, dialog);
                try { changed.Invoke(dialog, []); }
                finally { drawing.SetValue(null, null); }
                Require(updates.Count == 0 && (int)Get(items[0], "countToTransfer") == 0, "drawing changed caravan counts");
            }
            Invoke(session, "Notify_CountChanged", [null]);
            Require(updates.SequenceEqual(["escort", "supplies"]) && (int)Get(items[1], "countToTransfer") == 3,
                "same derived counts with or without a window");

            var bank = New("RimWorld.CompGenepackContainer");
            var building = New("Verse.ThingWithComps");
            Set(building, "mapIndexOrState", (sbyte)0);
            Set(building, "factionInt", own);
            Set(bank, "parent", building);
            var queue = ListOf("Verse.Thing");
            var pack = New("RimWorld.Genepack");
            Set(pack, "targetContainer", building);
            queue.Add(pack);
            queue.Add(null);
            Set(bank, "leftToLoad", queue);
            if (open) Call("Patches.GeneBankList", "RemoveInvalid", queue, 1);
            Require(queue.Count == 2, "drawing changed gene queue");
            Call("Patches.PruneGeneBankOrders", "Prefix", bank);
            Require(queue.Count == 0, "simulation failed to prune invalid orders");
            queue.Add(pack);
            Set(pack, "targetContainer", building);
            Call("Patches.GeneBankOrders", "SetAllowAll", bank, true);
            Require(queue.Count == 0 && Get(pack, "targetContainer") == null && (bool)Get(bank, "autoLoad"),
                "gene toggle must clear both ends");
        }
        Console.WriteLine("DIALOG asymmetric caravan and genepack windows");

        harmony.Patch(AccessTools.Method(G("RimWorld.Planet.Dialog_SplitCaravan"), "TrySplitCaravan"), prefix: Stub(nameof(Split)));
        object LoadedSplit()
        {
            var session = Activator.CreateInstance(M("Persistent.CaravanSplittingSession"), [null]);
            Set(session, "caravan", caravan);
            Set(session, "transferables", ListOf("RimWorld.TransferableOneWay"));
            var loaded = Reload(session, [null], caravan);
            Require(Get(loaded, "caravan") == caravan && (bool)Invoke(manager, "AddSession", loaded), "restore split");
            return loaded;
        }
        var cancel = LoadedSplit();
        Invoke(cancel, "CancelSplittingSession");
        Require(lastProxy == null && !((IList)Get(manager, "allSessions")).Contains(cancel), "cancel after load without a window");
        var accept = LoadedSplit();
        Invoke(accept, "AcceptSplitSession");
        Require(lastProxy != null && Get(lastProxy, "session") == accept && Get(lastProxy, "caravan") == caravan &&
            Get(lastProxy, "transferables") == Get(accept, "transferables") &&
            !((IList)Get(manager, "allSessions")).Contains(accept), "fresh split proxy after load");
        Console.WriteLine("DIALOG Scribe split accept and cancel without windows");

        var current = Static(G("Verse.Current"), "gameInt");
        var factions = New("RimWorld.FactionManager");
        Set(Get(current, "worldInt"), "factionManager", factions);
        Set(factions, "ofPlayer", own);
        Set(rival, "loadID", 23);
        Set(world, "factionData", Activator.CreateInstance(AccessTools.Field(world.GetType(), "factionData").FieldType));
        Set(Get(state, "gameComp"), "multifaction", true);
        var foreign = New("RimWorld.Planet.Caravan");
        Set(foreign, "factionInt", rival);
        var otherSplit = Activator.CreateInstance(M("Persistent.CaravanSplittingSession"), [null]);
        Set(otherSplit, "caravan", foreign);
        var sessions = (IList)Get(manager, "allSessions");
        var existing = sessions.Cast<object>().ToArray();
        var ownSplit = LoadedSplit();
        Require((bool)Invoke(manager, "AddSession", otherSplit), "parallel colony splits");
        Call("Persistent.CancelColonySessions", "Cancel", 23, false);
        Require(sessions.Contains(ownSplit) && !sessions.Contains(otherSplit) && existing.All(sessions.Contains),
            "abandonment must spare other colonies and growth choices");
        Call("Persistent.CancelColonySessions", "CancelOne", Invoke(ownSplit, "get_SessionId"));
        Require(sessions.Count == existing.Length && existing.All(sessions.Contains), "host cancels one split");
        Console.WriteLine("DIALOG parallel splits, vacancy and host cancellation");

        var ship = Activator.CreateInstance(G("RimWorld.Planet.Gravship"), true);
        var engine = New("RimWorld.Building_GravEngine");
        Set(engine, "factionInt", rival);
        Set(ship, "engine", engine);
        var marker = Activator.CreateInstance(G("RimWorld.GravshipLandingMarker"));
        Set(marker, "gravship", ship);
        Set(marker, "thingIDNumber", 162);
        var north = Static(G("Verse.Rot4"), "North");
        var east = Static(G("Verse.Rot4"), "East");
        Set(ship, "rotation", north);
        var cell = Activator.CreateInstance(G("Verse.IntVec3"), [1, 0, 2]);
        ((IDictionary)Get(ship, "foundations")).Add(cell, null);
        Invoke(marker, "CacheCells");
        var preview = Call("Patches.LandingOrders", "PreviewMarker", marker, north);
        Invoke(preview, "set_GravshipRotation", east);
        Require((bool)Call("Patches.LandingOrders", "Owned", marker, rival) &&
            !(bool)Call("Patches.LandingOrders", "Owned", marker, own), "landing owner");
        Require(Get(ship, "rotation").Equals(north) && Get(Get(preview, "gravship"), "rotation").Equals(east) &&
            ((IList)Get(marker, "gravshipCells"))[0].Equals(cell) && !((IList)Get(preview, "gravshipCells"))[0].Equals(cell),
            "preview rotation must leave the live ship and footprint unchanged");
        Console.WriteLine("DIALOG gravship owner and isolated rotated footprint");

        var pawn = New("Verse.Pawn");
        Set(pawn, "factionInt", rival);
        Set(pawn, "mapIndexOrState", (sbyte)-1);
        var job = G("Verse.AI.JobDriver");
        harmony.Patch(AccessTools.Method(job, "ExposeData"), prefix: new HarmonyMethod(M("ModCompat.JobSetupSave"), "Prefix"));
        harmony.Patch(AccessTools.Method(job, "SetupToils"), prefix: new HarmonyMethod(M("ModCompat.JobSetup"), "Prefix"),
            finalizer: new HarmonyMethod(M("ModCompat.JobSetup"), "Finalizer"));
        harmony.Patch(AccessTools.Method(job, "SetupToils"), prefix: Stub(nameof(Reconstruct)));
        checkJob = driver =>
        {
            Require(Get(factions, "ofPlayer") == rival, "mapless worker faction during setup");
            object[] args = [pawn, true];
            Require(!(bool)Call("ModCompat.CommonSense", "LoadCleaning", args) && !(bool)args[1], "saved cleaning choice");
            Require((int)Get(driver, "curToilIndex") == 21, "saved toil index");
        };
        foreach (var type in new[] { "Verse.AI.JobDriver_DoBill", "RimWorld.JobDriver_Ingest", "RimWorld.JobDriver_SocialRelax" })
        {
            var driver = Activator.CreateInstance(G(type));
            Set(driver, "curToilIndex", 21);
            Set(driver, "pawn", pawn);
            object[] scope = [driver, null];
            Call("ModCompat.JobSetup", "Prefix", scope);
            Call("ModCompat.CommonSense", "SaveCleaning", pawn, false);
            Call("ModCompat.JobSetup", "Finalizer", scope[1]);
            lastProxy = null;
            var loaded = Reload(driver, [], prepare: d => Set(d, "pawn", pawn));
            Require(lastProxy == loaded && Get(factions, "ofPlayer") == own, "restore faction after " + type);
        }
        checkJob = null;
        Set(Get(state, "gameComp"), "multifaction", false);
        Console.WriteLine("DIALOG saved cleaning variants and mapless job faction");
    }

    static Action<object> checkJob;
    static bool Reconstruct(object __instance)
    {
        checkJob(__instance);
        lastProxy = __instance;
        return false;
    }
}
