using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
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
        internal readonly MpTradeSession Session = session;
        internal readonly Window Window = window;
        internal bool Dirty;
    }

    private static readonly ConditionalWeakTable<Dialog_Trade, View> views = new();
    private static ConstructorInfo constructor;
    private static MethodInfo refresh;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string type = "DynamicTradeInterface.UserInterface.Window_DynamicTrade";
        var plan = new ModPatches(assembly, typeof(DynamicTrade));
        constructor = assembly.GetType(type, true).GetConstructor([typeof(bool)]) ?? throw new MissingMethodException(type);
        refresh = plan.Method(type, "RefreshData", "Void()");
        plan.Method(type, "PreOpen", "Void()");
        plan.Add("DynamicTradeInterface.Patches.Dialog_TradePatches", "Prefix", "static Void(Dialog_Trade,Boolean)", nameof(SinglePlayer));
        plan.Add("DynamicTradeInterface.Patches.GameSettings", "ExposeComponents", "static Void()", nameof(SinglePlayer));
        plan.Native(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents), nameof(Draw));
        plan.Native(typeof(Dialog_Trade), nameof(Dialog_Trade.CacheTradeables), postfix: nameof(Dirty));
        plan.Native(typeof(Dialog_Trade), nameof(Dialog_Trade.CountToTransferChanged), postfix: nameof(Dirty));
        plan.Add(type, "SettingsMenu_OnClosed", "Void(Object,Boolean)", nameof(RefreshLater));
        plan.Add(type, "Close", "Void(Boolean)", nameof(Cancel));
        plan.Add(type, "ExecuteTrade", "Void()", nameof(Execute));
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
        if (views.TryGetValue(__instance, out var view)) view.Dirty = true;
    }

    private static bool RefreshLater(Window __instance)
    {
        if (SinglePlayer()) return true;
        foreach (var pair in views)
            if (pair.Value.Window == __instance) pair.Value.Dirty = true;
        return false;
    }

    private static bool Draw(Dialog_Trade __instance, Rect __0)
    {
        var session = MpTradeSession.current;
        if (SinglePlayer() || TradingWindow.drawingTrade == null || session == null ||
            session.NegotiatorFaction != Multiplayer.RealPlayerFaction || !Multiplayer.ShouldSync) return true;

        var deal = session.deal;
        var currency = deal.CurrencyTradeable;
        int original = currency?.CountToTransfer ?? 0;
        Rand.PushState();
        SyncFieldUtil.FieldWatchPrefix();
        try
        {
            foreach (var row in deal.AllTradeables)
                if (row != currency || session.giftMode)
                    SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, row));
            deal.UpdateCurrencyCount();
            if (!views.TryGetValue(__instance, out var view))
            {
                var window = (Window)constructor.Invoke([session.giftsOnly]);
                window.PreOpen();
                view = new View(session, window);
                views.Add(__instance, view);
            }
            if (view.Dirty)
            {
                refresh.Invoke(view.Window, null);
                view.Dirty = false;
            }
            view.Window.windowRect = __0;
            view.Window.DoWindowContents(__0);
        }
        finally
        {
            if (currency != null && !session.giftMode) currency.CountToTransfer = original;
            Rand.PopState();
            SyncFieldUtil.FieldWatchPostfix();
        }
        return false;
    }

    private static void Gift(bool value)
    {
        if (SinglePlayer()) TradeSession.giftMode = value;
        else if (MpTradeSession.current is { giftsOnly: false } session && session.giftMode != value &&
            session.NegotiatorFaction == Multiplayer.RealPlayerFaction && Multiplayer.ShouldSync) session.ToggleGiftMode();
    }

    private static void ResetAfterToggle(TradeDeal deal)
    {
        if (SinglePlayer()) deal.Reset();
    }

    private static bool Reset()
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync && MpTradeSession.current?.NegotiatorFaction == Multiplayer.RealPlayerFaction)
            MpTradeSession.current?.Reset();
        return false;
    }

    private static bool Cancel()
    {
        if (SinglePlayer()) return true;
        if (TradingWindow.drawingTrade != null && MpTradeSession.current?.NegotiatorFaction == Multiplayer.RealPlayerFaction)
            TradingWindow.cancelPressed = true;
        return false;
    }

    private static bool Execute(Window __instance)
    {
        if (SinglePlayer()) return true;
        // A confirmation can outlive the session and its selected tab.
        if (!Multiplayer.ShouldSync) return false;
        foreach (var pair in views)
        {
            var session = pair.Value.Session;
            if (pair.Value.Window == __instance && session.NegotiatorFaction == Multiplayer.RealPlayerFaction &&
                Multiplayer.WorldComp.trading.Contains(session))
            {
                session.TryExecute();
                break;
            }
        }
        return false;
    }
}
