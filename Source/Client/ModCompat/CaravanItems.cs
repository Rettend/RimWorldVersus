using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class CaravanItems
{
    private static MethodInfo widgets;
    private static bool selectionEnabled, selectEverything;
    private static readonly ConditionalWeakTable<ISessionWithTransferables, object> opened = new();
    private static Action<bool> recache;
    private static System.WeakReference<List<TransferableOneWay>> displayedRows;
    private static System.WeakReference<Window> displayed;
    private static bool building;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "CaravanItemSelectionEnhanced.";
        const string buttons = root + "DoBottomButtons";
        var plan = new ModPatches(assembly, typeof(CaravanItems));
        plan.Add(root + "Dialog_FormCaravan_ItemPreselection", "Prefix", "static Void(Boolean&)", nameof(SinglePlayer));
        plan.Add(root + "CaravanUIUtility_Prefix", "CreateCaravanTransferableWidgetsPrefix",
            "static Boolean(List`1,String,IgnorePawnsInventoryMode,Func`1,Boolean,PlanetTile,Boolean)", nameof(VanillaWidgets));
        widgets = plan.targets[^1].method;
        plan.Add(root + "Dialog_LoadTransporters_Patches", "Prefix",
            "static Boolean(List`1&,TransferableOneWayWidget&,TransferableOneWayWidget&,Dialog_LoadTransporters,Map,List`1,Boolean,Single)",
            nameof(VanillaPods));
        plan.Add(root + "Dialog_FormCaravan_Patches", "Postfix", "static Void(Rect,Dialog_FormCaravan)", nameof(Form));
        plan.Add(root + "Dialog_TabSettings", "PreClose", "Void()", postfix: nameof(Invalidate));
        plan.Add(root + "Dialog_LoadTransporters_Patches", "Postfix", "static Void(Rect,Dialog_LoadTransporters,List`1)", nameof(Load));
        plan.Add(root + "AddSelectedMapItemsAndPawns", "AddSelectedItemsAndPawnsToTransferables", "static Void(List`1)", nameof(Selection));
        plan.Add(root + "FormCaravanComp_Transpiler", "DropDownMenu", "static Void(Map)", nameof(ReformMenu));
        plan.Native(typeof(SelectAllCaravanFormingProxy), "Prefix", nameof(SelectAll));
        var mod = LoadedModManager.GetMod(assembly.GetType(root + "Settings_CISE", true));
        var settings = mod.GetType().GetField("settings")?.GetValue(mod) ?? throw new MissingFieldException("settings");
        selectionEnabled = (bool)(settings.GetType().GetField("addSelectedItems")?.GetValue(settings)
            ?? throw new MissingFieldException("addSelectedItems"));
        selectEverything = (bool)(settings.GetType().GetField("showSelectEverything")?.GetValue(settings)
            ?? throw new MissingFieldException("showSelectEverything"));
        recache = plan.Method(buttons, "set_DoLoadingListRecache", "static Void(Boolean)").CreateDelegate<Action<bool>>();
        plan.Native(typeof(CaravanFormingProxy), nameof(CaravanFormingProxy.DoWindowContents), nameof(CheckCounts));
        plan.Native(typeof(TransporterLoadingProxy), nameof(TransporterLoadingProxy.DoWindowContents), nameof(CheckCounts));
        plan.Add(buttons, "ResetSelectedStuff", "static Void(List`1)", nameof(Reset), finalizer: nameof(End));
        plan.Add(buttons, "SelectAvailableStuffFromPreset", "static Void(PresetEntry,List`1,Boolean)", nameof(Preset), finalizer: nameof(End));
        plan.Native(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.CalculateAndRecacheTransferables), nameof(KeepForm));
        plan.Native(typeof(Dialog_LoadTransporters), nameof(Dialog_LoadTransporters.CalculateAndRecacheTransferables), nameof(KeepPods));
        plan.Native(typeof(Dialog_SplitCaravan), nameof(Dialog_SplitCaravan.CalculateAndRecacheTransferables), nameof(KeepSplit));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static void Invalidate() => displayed = null;
    private static bool Selection() => SinglePlayer();

    private static bool ReformMenu(Map __0)
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync)
            Find.WindowStack.Add(new FloatMenu([
                new FloatMenuOption("Kopp_CISE_ReformSelectEverything".Translate(), () => Reform(__0, true)),
                new FloatMenuOption("Kopp_CISE_ReformSelectNone".Translate(), () => Reform(__0, false))
            ]));
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Reform(Map map, bool all)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (widgets == null || !PlayerRelations.Player(actor) || actor != Faction.OfPlayer ||
            map.Parent?.GetComponent<FormCaravanComp>()?.CanReformNow() != true ||
            !map.mapPawns.FreeColonistsSpawned.Exists(p => p.Faction == actor)) return;
        var session = map.MpComp().CreateCaravanFormingSession(actor, true, null, false);
        if (session?.reform != true || session.faction != actor) return;
        SetCounts(session, all);
        if (TickPatch.currentExecutingCmdIssuedBySelf) session.OpenWindow();
    }

    private static bool SelectAll(Dialog_FormCaravan __0)
    {
        if (SinglePlayer() || !selectEverything || __0 is not CaravanFormingProxy proxy || proxy != CaravanFormingProxy.drawing)
            return true;
        if (proxy.Session is { } session) MpTransferableReference.Reset(session, () => SetCounts(session, true));
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void SetCounts(CaravanFormingSession session, bool all)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (widgets == null || !PlayerRelations.Player(actor) || actor != Faction.OfPlayer || session.faction != actor ||
            session.map.MpComp().sessionManager.GetFirstWithId<CaravanFormingSession>(session.SessionId) != session) return;
        MpTransferableReference.Discard(session);
        foreach (var row in session.transferables)
        {
            bool allowed = all && row.HasAnyThing && row.things.TrueForAll(t => SendablePawns.Available(t, actor));
            row.AdjustTo(allowed ? row.GetMaximumToTransfer() : 0);
        }
        session.Notify_CountChanged(null);
    }

    private static bool VanillaWidgets(ref bool __result)
    {
        if (SinglePlayer() || building) return true;
        __result = true;
        return false;
    }

    private static bool VanillaPods(ref bool __result)
    {
        if (SinglePlayer()) return true;
        __result = true;
        return false;
    }

    private static bool KeepForm(Dialog_FormCaravan __instance) =>
        __instance is not CaravanFormingProxy || !Multiplayer.InInterface;

    private static bool KeepPods(Dialog_LoadTransporters __instance) =>
        __instance is not TransporterLoadingProxy { itemsReady: true, pawnsTransfer: not null } || !Multiplayer.InInterface;

    private static bool KeepSplit(Dialog_SplitCaravan __instance) =>
        __instance is not CaravanSplittingProxy || !Multiplayer.InInterface;

    private static void CheckCounts(Window __instance)
    {
        if (__instance is CaravanFormingProxy { Session.uiDirty: true } or TransporterLoadingProxy { Session.uiDirty: true })
            recache(true);
    }

    private static bool Form(Dialog_FormCaravan __1)
    {
        if (SinglePlayer()) return true;
        if (__1 is not CaravanFormingProxy proxy || proxy.Session is not { } session) return false;
        return Display(proxy, session, session.transferables, proxy.IgnoreInventoryMode, () => proxy.MassCapacity - proxy.MassUsage,
            proxy.AutoStripSpawnedCorpses, proxy.CurrentTile, session.mapAboutToBeRemoved, session.reform);
    }

    private static bool Load(Dialog_LoadTransporters __1)
    {
        if (SinglePlayer()) return true;
        if (__1 is not TransporterLoadingProxy proxy || proxy.Session is not { } session) return false;
        return Display(proxy, session, session.transferables, IgnorePawnsInventoryMode.IgnoreIfAssignedToUnload,
            () => proxy.MassCapacity - proxy.MassUsage, true, session.map.Tile, false);
    }

    private static bool Display(Window dialog, ISessionWithTransferables session, List<TransferableOneWay> rows, IgnorePawnsInventoryMode mode,
        Func<float> mass, bool strip, PlanetTile tile, bool readOnly, bool reform = false)
    {
        if (!Multiplayer.ShouldSync || SyncSessionWithTransferablesMarker.DrawnSessionWithTransferables != session) return false;
        if (displayed != null && displayed.TryGetTarget(out var current) && current == dialog &&
            displayedRows.TryGetTarget(out var previous) && previous == rows) return true;
        Rand.PushState();
        try
        {
            building = true;
            widgets.Invoke(null, [rows, "FormCaravanColonyThingCountTip".Translate().ToString(), mode, mass, strip, tile, readOnly]);
            recache(true);
            displayedRows = new(rows);
            displayed = new(dialog);
            if (!opened.TryGetValue(session, out _))
            {
                opened.Add(session, new object());
                if (selectionEnabled && !readOnly && !reform && !rows.Exists(row => row.CountToTransfer != 0))
                {
                    bool watch = false;
                    try
                    {
                        if (Watch(rows, ref watch))
                            foreach (var selected in Find.Selector.SelectedObjects)
                                if (selected is Thing { Spawned: true } item && rows.Find(r => r.things.Contains(item)) is { } row)
                                    row.AdjustTo(Math.Min(row.GetMaximumToTransfer(), row.CountToTransfer + item.stackCount));
                    }
                    finally { End(watch); }
                }
            }
        }
        finally
        {
            building = false;
            Rand.PopState();
        }
        return true;
    }

    private static bool Reset(List<TransferableOneWay> __0, ref bool __state) => Watch(__0, ref __state);
    private static bool Preset(List<TransferableOneWay> __1, ref bool __state) => Watch(__1, ref __state);

    private static bool Watch(List<TransferableOneWay> rows, ref bool state)
    {
        if (SinglePlayer()) return true;
        if (!Multiplayer.ShouldSync) return false;
        var form = Find.WindowStack.WindowOfType<CaravanFormingProxy>()?.Session;
        var pods = Find.WindowStack.WindowOfType<TransporterLoadingProxy>()?.Session;
        ISessionWithTransferables session = form?.transferables == rows ? form : pods?.transferables == rows ? pods : null;
        if (session == null) return false;
        SyncFieldUtil.FieldWatchPrefix();
        state = true;
        foreach (var row in rows)
            if (row.HasAnyThing) SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, row));
        return true;
    }

    private static void End(bool __state)
    {
        if (__state) SyncFieldUtil.FieldWatchPostfix();
    }
}
