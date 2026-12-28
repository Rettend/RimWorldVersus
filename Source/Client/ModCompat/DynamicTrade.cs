using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;
using Multiplayer.Client.Persistent;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class DynamicTrade
{
    private sealed class View(MpTradeSession session, Window window)
    {
        internal Dialog_Trade Dialog;
        internal bool Gift;
        internal int[] Quote;
        internal readonly Dictionary<Tradeable, int> Counts = new();
        internal readonly MpTradeSession Session = session;
        internal readonly Window Window = window;
        internal bool Dirty;
    }

    private static View active;
    private static ConstructorInfo constructor, caravanConstructor, notificationConstructor;
    private static MethodInfo refresh, refreshUI, initialize;
    private static FieldInfo caravan, rows, notifications, enabled, expression;
    private static Game preferenceGame;
    private static string preferencePath;
    private static MethodInfo execute, edit, quote;
    private static FieldInfo valid;

    private static void LoadPreferences()
    {
        if (preferenceGame == Current.Game) return;
        Disconnect();
        preferenceGame = Current.Game;
        var info = Find.World.info;
        preferencePath = Path.Combine(GenFilePaths.ConfigFolderPath, $"VersusTrade-{info.Seed:X8}-{info.persistentRandomValue:X8}.txt");
        var list = (IList)Activator.CreateInstance(notifications.FieldType);
        notifications.SetValue(null, list);
        try
        {
            if (!File.Exists(preferencePath)) return;
            foreach (var line in File.ReadLines(preferencePath))
            {
                if (line.Length < 2) continue;
                var entry = notificationConstructor.Invoke([Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(1)))]);
                enabled.SetValue(entry, line[0] == '1');
                list.Add(entry);
            }
        }
        catch (Exception e) { Log.Warning($"Multiplayer: unable to read trade notifications: {e.Message}"); }
    }

    private static void SavePreferences()
    {
        if (preferenceGame == null) return;
        try
        {
            var lines = new List<string>();
            foreach (var item in (IList)notifications.GetValue(null))
                if (expression.GetValue(item) is string text)
                    lines.Add(((bool)enabled.GetValue(item) ? "1" : "0") + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
            File.WriteAllLines(preferencePath, lines);
        }
        catch (Exception e) { Log.Warning($"Multiplayer: unable to save trade notifications: {e.Message}"); }
    }

    private static void Closed(Window __instance)
    {
        if (__instance is TradingWindow) Release();
    }

    private static void Changed(Game __0)
    {
        if (preferenceGame != null && preferenceGame != __0) Disconnect();
    }

    private static void Disconnect()
    {
        if (preferenceGame == null) return;
        Release();
        SavePreferences();
        preferenceGame = null;
        notifications.SetValue(null, Activator.CreateInstance(notifications.FieldType));
    }

    private static void Release()
    {
        if (active == null) return;
        var window = active.Window;
        active = null;
        SavePreferences();
        try
        {
            DragSliderManager.ForceStop();
            try { window.PreClose(); }
            finally { window.PostClose(); }
        }
        catch (Exception e) { Log.Error($"Multiplayer: trade cleanup failed: {e.GetBaseException().Message}"); }
    }

    private static void Switch()
    {
        if (active != null && active.Session != MpTradeSession.current) Release();
    }

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string type = "DynamicTradeInterface.UserInterface.Window_DynamicTrade";
        var plan = new ModPatches(assembly, typeof(DynamicTrade));
        // The live-session branch submits a quoted preview instead of the shared deal.
        execute = typeof(MpTradeSession).GetMethod(nameof(MpTradeSession.TryExecute)) ?? throw new MissingMethodException("TryExecute");
        if (execute.GetParameters().Length != 0)
        {
            edit = AccessTools.DeclaredMethod(typeof(TradingWindow), "Edit", [typeof(Tradeable)]) ?? throw new MissingMethodException("Edit");
            quote = typeof(MpTradeDeal).GetMethod("Quote") ?? throw new MissingMethodException("Quote");
            valid = Field(typeof(TradingWindow), "validCounts");
            if (!TransferEdits.Available) throw new MissingMethodException("FlushSession");
        }
        constructor = assembly.GetType(type, true).GetConstructor([typeof(bool)]) ?? throw new MissingMethodException(type);
        refresh = plan.Method(type, "RefreshData", "Void()");
        refreshUI = plan.Method(type, "RefreshUI", "Void()");
        FieldInfo Field(Type owner, string name) => AccessTools.Field(owner, name) ?? throw new MissingFieldException(owner.FullName, name);
        caravan = Field(constructor.DeclaringType, "_caravanWidget");
        rows = Field(constructor.DeclaringType, "_tradeables");
        caravanConstructor = caravan.FieldType.GetConstructor([typeof(List<Tradeable>), typeof(Tradeable)])
            ?? throw new MissingMethodException("CaravanWidget");
        initialize = plan.Method(caravan.FieldType.FullName, "Initialize", "Void()");
        notifications = Field(assembly.GetType("DynamicTradeInterface.Patches.GameSettings", true), "Notifications");
        var entry = notifications.FieldType.GetGenericArguments()[0];
        notificationConstructor = entry.GetConstructor([typeof(string)]) ?? throw new MissingMethodException(entry.FullName);
        enabled = Field(entry, "Active");
        expression = Field(entry, "RegExText");
        plan.Add(type, "SaveFilterAsPreset", "Void()", postfix: nameof(SavePreferences));
        plan.Add("DynamicTradeInterface.UserInterface.Dialog_Notifications", "PreClose", "Void()", postfix: nameof(SavePreferences));
        plan.Native(typeof(Current), "set_Game", nameof(Changed));
        plan.Native(typeof(Multiplayer), nameof(Multiplayer.StopMultiplayer), nameof(Disconnect));
        plan.Native(typeof(Window), nameof(Window.PostClose), nameof(Closed));
        plan.Native(typeof(TradingWindow), nameof(TradingWindow.Notify_RemovedSession), nameof(Release));
        plan.Method(type, "PreClose", "Void()");
        plan.Method(type, "PostClose", "Void()");
        plan.Method(type, "PreOpen", "Void()");
        plan.Add("DynamicTradeInterface.Patches.Dialog_TradePatches", "Prefix", "static Void(Dialog_Trade,Boolean)", nameof(SinglePlayer));
        plan.Add("DynamicTradeInterface.Patches.GameSettings", "ExposeComponents", "static Void()", nameof(SinglePlayer));
        plan.Native(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents), nameof(Draw));
        plan.Native(typeof(Dialog_Trade), nameof(Dialog_Trade.CacheTradeables), postfix: nameof(Dirty));
        plan.Native(typeof(Dialog_Trade), nameof(Dialog_Trade.CountToTransferChanged), postfix: nameof(Dirty));
        plan.Add(type, "SettingsMenu_OnClosed", "Void(Object,Boolean)", nameof(RefreshLater));
        plan.Add(type, "Close", "Void(Boolean)", nameof(Cancel));
        plan.Add(type, "ExecuteTrade", "Void()", nameof(Execute));
        plan.Add(type, "ConfirmTrade", "Void()", nameof(Confirm));
        plan.Add(type, "ResetTrade", "Void()", nameof(Reset));
        plan.Add("DynamicTradeInterface.UserInterface.CaravanWidget", "Initialize", "Void()", change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.Planet.Caravan.Notify_StartedTrading", 1,
                AccessTools.Method(typeof(DynamicTrade), nameof(Notify))));
        plan.Add(type, "DoWindowContents", "Void(Rect)", change: il =>
        {
            ModPatches.Replace(il, OpCodes.Stsfld, "RimWorld.TradeSession.giftMode", 2,
                AccessTools.Method(typeof(DynamicTrade), nameof(Gift)));
            ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.TradeDeal.Reset", 2,
                AccessTools.Method(typeof(DynamicTrade), nameof(ResetAfterToggle)));
        });
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static void Notify(Caravan caravan)
    {
        if (SinglePlayer()) caravan.Notify_StartedTrading();
    }

    private static void Dirty(Dialog_Trade __instance)
    {
        if (active?.Dialog == __instance) active.Dirty = true;
    }

    private static bool RefreshLater(Window __instance)
    {
        if (SinglePlayer()) return true;
        if (active?.Window == __instance) active.Dirty = true;
        return false;
    }

    private static bool Draw(Dialog_Trade __instance, Rect __0)
    {
        var session = MpTradeSession.current;
        Switch();
        if (SinglePlayer() || TradingWindow.drawingTrade == null || session == null ||
            session.NegotiatorFaction != Multiplayer.RealPlayerFaction || !Multiplayer.ShouldSync) return true;

        var deal = TradeSession.deal;
        var currency = deal.CurrencyTradeable;
        int original = currency?.CountToTransfer ?? 0;
        Rand.PushState();
        if (edit == null) SyncFieldUtil.FieldWatchPrefix();
        try
        {
            if (edit == null)
                foreach (var row in deal.AllTradeables)
                    if (row != currency || session.giftMode)
                        SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, row));
            deal.UpdateCurrencyCount();
            LoadPreferences();
            if (active?.Dialog != __instance)
            {
                Release();
                var window = (Window)constructor.Invoke([session.giftsOnly]);
                window.PreOpen();
                active = new View(session, window) { Dialog = __instance, Gift = session.giftMode };
            }
            var view = active;
            if (view.Dirty || view.Gift != session.giftMode)
            {
                refresh.Invoke(view.Window, null);
                var widget = caravanConstructor.Invoke([rows.GetValue(view.Window), currency]);
                caravan.SetValue(view.Window, widget);
                initialize.Invoke(widget, null);
                refreshUI.Invoke(view.Window, null);
                view.Gift = session.giftMode;
                view.Dirty = false;
            }
            view.Window.windowRect = __0;
            if (edit != null)
            {
                view.Counts.Clear();
                foreach (var row in deal.AllTradeables)
                    if (row != currency || session.giftMode) view.Counts.Add(row, row.CountToTransfer);
            }
            view.Window.DoWindowContents(__0);
            if (edit != null) SendEdits(view);
        }
        finally
        {
            if (edit == null && currency != null && !session.giftMode) currency.CountToTransfer = original;
            Rand.PopState();
            if (edit == null) SyncFieldUtil.FieldWatchPostfix();
        }
        return false;
    }

    private static void Gift(bool value)
    {
        if (SinglePlayer()) TradeSession.giftMode = value;
        else if (MpTradeSession.current is { giftsOnly: false } session && session.giftMode != value &&
            session.NegotiatorFaction == Multiplayer.RealPlayerFaction && Multiplayer.ShouldSync &&
            TransferEdits.Flush(session, true)) session.ToggleGiftMode();
    }

    private static void ResetAfterToggle(TradeDeal deal)
    {
        if (SinglePlayer()) deal.Reset();
    }

    private static bool Reset()
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync && MpTradeSession.current is { } session &&
            session.NegotiatorFaction == Multiplayer.RealPlayerFaction && TransferEdits.Flush(session, true)) session.Reset();
        return false;
    }

    private static bool Cancel()
    {
        if (SinglePlayer()) return true;
        if (TradingWindow.drawingTrade != null && MpTradeSession.current?.NegotiatorFaction == Multiplayer.RealPlayerFaction)
            TradingWindow.cancelPressed = true;
        return false;
    }

    private static void SendEdits(View view)
    {
        foreach (var (row, count) in view.Counts)
            if (row.CountToTransfer != count) edit.Invoke(TradingWindow.drawingTrade, [row]);
        view.Counts.Clear();
    }

    private static bool Confirm(Window __instance)
    {
        if (SinglePlayer() || edit == null) return true;
        if (active?.Window != __instance || TradingWindow.drawingTrade is not { } window) return false;
        SendEdits(active);
        TradeSession.deal.UpdateCurrencyCount();
        active.Quote = (bool)valid.GetValue(window) ? (int[])quote.Invoke(TradeSession.deal, null) : null;
        return active.Quote != null;
    }

    private static bool Execute(Window __instance)
    {
        if (SinglePlayer()) return true;
        // A confirmation can outlive the session and its selected tab.
        if (!Multiplayer.ShouldSync) return false;
        if (active?.Window == __instance && active.Session.NegotiatorFaction == Multiplayer.RealPlayerFaction &&
            Multiplayer.WorldComp.trading.Contains(active.Session) && TransferEdits.Flush(active.Session, false))
        {
            if (edit == null) execute.Invoke(active.Session, null);
            else if (active.Quote != null) execute.Invoke(active.Session, [active.Quote]);
            active.Quote = null;
        }
        return false;
    }
}
