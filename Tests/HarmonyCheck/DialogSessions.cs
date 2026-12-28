using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml;
using HarmonyLib;

internal static partial class DialogSessions
{
    static object lastProxy, splitItem;
    static List<string> updates = new();
    static object Get(object obj, string name) => AccessTools.Field(obj.GetType(), name).GetValue(obj);
    static void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
    static void Require(bool ok, string action)
    {
        if (!ok) throw new Exception("Dialog sessions: " + action);
    }

    // Stand in for world generation, map pathfinding and the native inventory transfer.
    static bool RecacheSplit(object __instance)
    {
        var rows = (IList)Get(__instance, "transferables");
        Require(rows == Get(Get(__instance, "session"), "transferables"), "proxy starts with restored rows");
        Set(__instance, "transferables", Activator.CreateInstance(rows.GetType()));
        if (splitItem != null)
            AccessTools.Method(__instance.GetType(), "AddToTransferables").Invoke(__instance, [splitItem]);
        return false;
    }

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

    static void CheckManualLists(Assembly mp)
    {
        var prefix = mp.GetType("Multiplayer.Client.Patches.GeneBankOrders", true).GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic);
        var il = PatchProcessor.GetOriginalInstructions(prefix);
        int Call(string name) => il.FindIndex(i => i.operand is MethodInfo m && m.Name == name);
        var contained = Call("ListContainedGenepacks");
        var queue = Call("ListGenepacksToLoad");
        var available = Call("ListGenepacksOnMap");
        Require(contained >= 0 && queue > contained && available > queue, "gene bank list order");
        var guard = il.Skip(contained + 1).Take(queue - contained - 1).Single(i =>
            i.opcode == System.Reflection.Emit.OpCodes.Brtrue || i.opcode == System.Reflection.Emit.OpCodes.Brtrue_S);
        Require(il[il.IndexOf(guard) - 1].operand is FieldInfo { Name: "autoLoad" } &&
            il.Skip(available + 1).Any(i => i.labels.Contains((System.Reflection.Emit.Label)guard.operand)),
            "automatic loading skips both manual gene bank lists");
    }

    static IList RegisterCommands(Assembly mp, Harmony harmony)
    {
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        foreach (var name in new[] { "PatchMethodForSync", "PatchMethodForDialogNodeTreeSync" })
            harmony.Patch(AccessTools.Method(M("SyncUtil"), name), prefix: new HarmonyMethod(typeof(DialogSessions), nameof(SkipPatch)));
        // Publicized game references expose private generic methods as inherited. Collect widget handlers without detouring them.
        var rituals = Assembly.Load("MultiplayerLoader").GetType("MultiplayerLoader.SyncRituals");
        var patched = (HashSet<MethodBase>)AccessTools.Field(rituals, "runtimePatchedMethods").GetValue(null);
        foreach (var widget in new[] { "PawnRitualRoleSelectionWidget", "PawnPsychicRitualRoleSelectionWidget" })
            patched.UnionWith(Assembly.Load("Assembly-CSharp").GetType("RimWorld." + widget, true).GetMethods(AccessTools.all));
        var common = AccessTools.Field(M("Multiplayer"), "serialization").FieldType.Assembly;
        AccessTools.Field(common.GetType("Multiplayer.Client.MpReflection"), "allAssembliesHook").SetValue(null,
            (Func<IEnumerable<Assembly>>)(() => AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic)));
        AccessTools.Method(M("Util.TypeCache"), "CacheTypeByName").Invoke(null, null);
        foreach (var name in new[] { "RwSerialization", "SyncDict", "SyncMethods", "SyncFields", "SyncDelegates" })
            AccessTools.Method(M(name), "Init").Invoke(null, null);
        var sync = M("Sync");
        AccessTools.Method(sync, "RegisterAllAttributes").Invoke(null, [mp]);
        AccessTools.Method(sync, "PostInitHandlers").Invoke(null, null);
        var handlers = (IList)AccessTools.Field(sync, "handlers").GetValue(null);
        Console.WriteLine($"COMMAND {handlers.Count} handlers");
        return handlers;
    }

    static bool ActiveAssemblies(ref IEnumerable<Assembly> __result)
    {
        __result = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic);
        return false;
    }

    static bool SkipPatch() => false;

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
        harmony.Patch(AccessTools.PropertyGetter(G("Verse.GenTypes"), "AllActiveAssemblies"),
            prefix: new HarmonyMethod(typeof(DialogSessions), nameof(ActiveAssemblies)));
        var state = Static(M("Multiplayer"), "game");
        var world = Get(state, "worldComp");
        var manager = Get(world, "sessionManager");
        var comp = ((IList)Get(state, "mapComps"))[0];
        var map = Get(comp, "map");
        AccessTools.Field(G("Verse.Prefs"), "data").SetValue(null, New("Verse.PrefsData"));
        var scribe = G("Verse.Scribe");
        var mode = AccessTools.Field(scribe, "mode");
        object Reload(object instance, object[] ctor, object[] references = null, Action<object> prepare = null)
        {
            var xml = new XmlDocument();
            xml.LoadXml((string)Invoke(Static(scribe, "saver"), "DebugOutputFor", instance));
            var loader = Static(scribe, "loader");
            mode.SetValue(null, Enum.Parse(mode.FieldType, "LoadingVars"));
            foreach (var reference in references ?? [])
                Invoke(Get(Get(loader, "crossRefs"), "loadedObjectDirectory"), "RegisterLoaded", reference);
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
        CheckManualLists(mp);
        Console.WriteLine("DIALOG asymmetric caravan and genepack windows");

        var splitDialog = G("RimWorld.Planet.Dialog_SplitCaravan");
        harmony.Patch(AccessTools.Method(splitDialog, "CalculateAndRecacheTransferables"), prefix: Stub(nameof(RecacheSplit)));
        harmony.Patch(AccessTools.Method(splitDialog, "TrySplitCaravan"), prefix: Stub(nameof(Split)));
        var stack = New("Verse.ThingWithComps");
        var stackDef = New("Verse.ThingDef");
        Set(stackDef, "defName", "SplitItem");
        Set(stack, "def", stackDef);
        Set(stack, "thingIDNumber", 91);
        Set(stack, "stackCount", 5);
        Set(stack, "mapIndexOrState", (sbyte)-1);
        object LoadedSplit()
        {
            var session = Activator.CreateInstance(M("Persistent.CaravanSplittingSession"), [null]);
            Set(session, "caravan", caravan);
            Set(session, "owner", own);
            var rows = ListOf("RimWorld.TransferableOneWay");
            var row = Activator.CreateInstance(G("RimWorld.TransferableOneWay"));
            ((IList)Get(row, "things")).Add(stack);
            Set(row, "countToTransfer", 3);
            rows.Add(row);
            Set(session, "transferables", rows);
            var loaded = Reload(session, [null], [caravan, own, stack]);
            Require(Get(loaded, "caravan") == caravan && Get(loaded, "owner") == own &&
                (bool)Invoke(manager, "AddSession", loaded), "restore split");
            return loaded;
        }
        var cancel = LoadedSplit();
        Invoke(cancel, "CancelSplittingSession");
        Require(lastProxy == null && !((IList)Get(manager, "allSessions")).Contains(cancel), "cancel after load without a window");
        var stale = LoadedSplit();
        Invoke(stale, "AcceptSplitSession", new[] { 91, 4 });
        Require(lastProxy == null && !((IList)Get(manager, "allSessions")).Contains(stale), "reject changed split request");
        var missing = LoadedSplit();
        Invoke(missing, "AcceptSplitSession", new[] { 91, 3 });
        Require(lastProxy == null && !((IList)Get(manager, "allSessions")).Contains(missing), "reject missing split item");
        var accept = LoadedSplit();
        var request = (int[])Call("Persistent.LiveTransferables", "Snapshot", Get(accept, "transferables"), null);
        Require(request.SequenceEqual([91, 3]), "restored split selection");
        splitItem = stack;
        try { Invoke(accept, "AcceptSplitSession", request); }
        finally { splitItem = null; }
        Require(lastProxy != null && Get(lastProxy, "session") == accept && Get(lastProxy, "caravan") == caravan &&
            Get(lastProxy, "transferables") != Get(accept, "transferables") &&
            (int)Get(((IList)Get(lastProxy, "transferables"))[0], "countToTransfer") == 3 &&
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
        Set(otherSplit, "owner", rival);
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

        CheckSavedSessions(game, mp, map, caravan, own, rival, harmony);
        var handlers = RegisterCommands(mp, harmony);
        OwnedCommands.Check(game, mp, handlers, own, rival, caravan, harmony);
        CheckRituals(game, mp, map, own);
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
        var client = Static(M("Multiplayer"), "session");
        var players = (IList)Activator.CreateInstance(AccessTools.Field(client.GetType(), "players").FieldType);
        Set(client, "players", players);
        var pilot = RuntimeHelpers.GetUninitializedObject(M("PlayerInfo"));
        Set(pilot, "factionId", 23);
        Require((bool)Call("Patches.LandingOrders", "CanRecover", marker), "vacant landing");
        players.Add(pilot);
        Require(!(bool)Call("Patches.LandingOrders", "CanRecover", marker), "pilot rejoined");
        players.Clear();
        var controller = New("Verse.WorldComponent_GravshipController");
        var planet = Get(current, "worldInt");
        var components = (IList)Activator.CreateInstance(AccessTools.Field(planet.GetType(), "components").FieldType);
        components.Add(controller);
        Set(planet, "components", components);
        Set(controller, "world", planet);
        var payload = Call("Patches.LandingOrders", "AbortCommand", controller);
        var common = AccessTools.Field(M("Multiplayer"), "serialization").FieldType.Assembly;
        var reader = Activator.CreateInstance(common.GetType("Multiplayer.Common.ByteReader"), [payload]);
        var abort = handlers[(int)Invoke(reader, "ReadInt32")];
        Require(((MethodInfo)Get(abort, "method")).Name == "AbortLanding" && Invoke(abort, "ReadTarget", reader) == controller &&
            (int)Invoke(reader, "get_Left") == 0, "host recovery uses registered abort format");
        Console.WriteLine("DIALOG vacant landing, reconnect and native abort command");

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
