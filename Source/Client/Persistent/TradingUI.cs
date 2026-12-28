using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Util;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Persistent;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace Multiplayer.Client
{

    public class TradingWindow : Window, ISwitchToMap
    {
        public static TradingWindow drawingTrade;
        public static bool cancelPressed;

        public override Vector2 InitialSize => new Vector2(1024f, UI.screenHeight);

        public TradingWindow()
        {
            closeOnAccept = false;
            absorbInputAroundWindow = true;
        }

        public int selectedTab = -1;
        internal MpTradeSession Selected => Multiplayer.WorldComp.trading.ElementAtOrDefault(selectedTab)
            is { Visible: true } session ? session : null;
        private int selectedSession = -1;
        private Dialog_Trade dialog;
        internal MpTradeDeal offer;
        internal int[] quote;

        private static List<TabRecord> tabs = new List<TabRecord>();

        public override void DoWindowContents(Rect inRect)
        {
            added.RemoveAll(kv => Time.time - kv.Value > 1f);

            tabs.Clear();
            var trading = Multiplayer.WorldComp.trading;
            for (int i = 0; i < trading.Count; i++)
            {
                if (!trading[i].Visible) continue;
                int j = i;
                tabs.Add(new TabRecord(trading[i].Label, () => selectedTab = j, () => selectedTab == j));
            }

            if (Selected == null) selectedTab = trading.FindIndex(t => t.Visible);

            if (selectedTab == -1 || tabs.Count == 0)
            {
                Close();
                return;
            }

            int rows = Mathf.CeilToInt(tabs.Count / 3f);
            inRect.yMin += rows * TabDrawer.TabHeight + 3;
            TabDrawer.DrawTabs(inRect, tabs);

            inRect.yMin += 10f;

            var session = Selected;
            var map = session.Map;
            map.PushFaction(session.NegotiatorFaction);
            try
            {
                bool switched = selectedSession != session.SessionId || preview?.session != session;
                bool refresh = switched || preview.revision != session.deal.revision;
                if (refresh)
                {
                    if (switched)
                    {
                        selectedSession = session.SessionId;
                        dialog = MpUtil.NewObjectNoCtor<Dialog_Trade>();
                        dialog.quickSearchWidget = new QuickSearchWidget();
                        dialog.giftsOnly = session.giftsOnly;
                        dialog.sorter1 = TransferableSorterDefOf.Category;
                        dialog.sorter2 = TransferableSorterDefOf.MarketValue;
                        offer = null;
                        added.Clear();
                    }
                    RebuildPreview(session, switched);
                }

                MpTradeSession.SetPreview(preview);
                drawingTrade = this;
                RefreshCounts();
                if (refresh)
                {
                    dialog.CacheTradeables();
                    dialog.CountToTransferChanged();
                }

                GUI.BeginGroup(inRect);
                {
                    dialog.DoWindowContents(inRect.AtZero());
                }
                GUI.EndGroup();

                int? traderLeavingIn = GetTraderTime(TradeSession.trader);
                if (traderLeavingIn != null)
                {
                    float num = inRect.width - 590f;
                    Rect position = new Rect(inRect.x + num, inRect.y, inRect.width - num, 58f);
                    Rect traderNameRect = new Rect(position.x + position.width / 2f, position.y, position.width / 2f - 1f, position.height);
                    Rect traderTimeRect = traderNameRect.Up(traderNameRect.height - 5f);

                    Text.Anchor = TextAnchor.LowerRight;
                    Widgets.Label(traderTimeRect, "MpTraderLeavesIn".Translate(traderLeavingIn?.ToStringTicksToPeriod()));
                    Text.Anchor = TextAnchor.UpperLeft;
                }

                if (cancelPressed)
                {
                    CancelTradeSession(session);
                    cancelPressed = false;
                }
            }
            finally
            {
                drawingTrade = null;
                MpTradeSession.SetTradeSession(null);
                map.PopFaction();
            }
        }

        private int? GetTraderTime(ITrader trader)
        {
            if (trader is Pawn pawn)
            {
                Lord lord = pawn.GetLord();
                if (lord == null) return null;

                if (lord.LordJob is LordJob_VisitColony || lord.LordJob is LordJob_TradeWithColony)
                {
                    Transition transition = lord.graph.transitions.FirstOrDefault(t => t.preActions.Any(a => a is TransitionAction_CheckGiveGift));
                    if (transition == null) return null;

                    var trigger = transition.triggers.OfType<Trigger_TicksPassed>().FirstOrDefault();
                    return trigger?.TicksLeft;
                }
            }
            else if (trader is TradeShip ship)
            {
                return ship.ticksUntilDeparture;
            }

            return null;
        }

        private readonly Dictionary<Tradeable, MpTransferableReference> sources = new();
        internal MpTradeDeal preview;
        private bool validCounts;

        internal int[] CaptureQuote()
        {
            var result = validCounts ? preview.Quote() : null;
            if (result == null) MpTradeSession.ShowChangedOffer();
            return result;
        }

        private void RebuildPreview(MpTradeSession session, bool switched)
        {
            var previous = switched ? null : new HashSet<Transferable>(sources.Values.Select(s => s.transferable));
            preview = session.deal.CreatePreview();
            sources.Clear();
            for (int i = 0; i < preview.tradeables.Count; ++i)
            {
                var row = preview.tradeables[i];
                var original = session.deal.tradeables[i];
                sources[row] = new MpTransferableReference(session, original);
                if (previous != null && !previous.Contains(original) && row.IsThing) added[row] = Time.time;
            }
        }

        private void RefreshCounts()
        {
            validCounts = true;
            foreach (var (row, source) in sources)
            {
                if (!row.Interactive) continue;
                int count = source.EditedCount;
                if (count != 0 && (!row.TraderWillTrade || row.ClampAmount(count) != count ||
                    row.thingsTrader.Any(t => t.Destroyed) || row.thingsColony.Any(t => t.Destroyed)))
                {
                    validCounts = false;
                    count = 0;
                }
                if (row.CountToTransfer == count) continue;
                row.ForceTo(count);
                dialog.CountToTransferChanged();
            }
        }

        internal void Edit(Tradeable row)
        {
            if (preview.session.NegotiatorFaction == Multiplayer.RealPlayerFaction && row.Interactive &&
                sources.TryGetValue(row, out var source))
                source.Edit(row.CountToTransfer);
        }

        public void Notify_RemovedSession(int index)
        {
            if (selectedTab == index) Close();
            else if (selectedTab > index) selectedTab--;
        }

        [SyncMethod]
        static void CancelTradeSession(MpTradeSession session)
        {
            Multiplayer.WorldComp.RemoveTradeSession(session);
        }

        public Dictionary<Tradeable, float> added = new Dictionary<Tradeable, float>();
        public static List<Tradeable> AllTradeables()
        {
            var list = new List<Tradeable>();

            foreach (Tradeable t in TradeSession.deal.AllTradeables)
            {
                if (!TradeSession.giftMode || t.FirstThingColony != null)
                    list.Add(t);
            }

            return list;
        }
    }

    [HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText), typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor))]
    static class DisableTradeControlButtonsForOtherFactions
    {
        static bool Prefix(Rect rect, string label, ref bool __result)
        {
            if (TradingWindow.drawingTrade == null || MpTradeSession.current.NegotiatorFaction == Multiplayer.RealPlayerFaction)
                return true;

            if (label != "ResetButton".Translate() && label != "CancelButton".Translate() && label != "OfferGifts".Translate() && label != "AcceptButton".Translate())
                return true;

            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonImageWithBG))]
    static class DisableTradeModeButtonForOtherFactions
    {
        static bool Prefix(Rect butRect, Texture2D image, ref bool __result)
        {
            if (TradingWindow.drawingTrade == null || MpTradeSession.current.NegotiatorFaction == Multiplayer.RealPlayerFaction)
                return true;

            if (image != MultiplayerStatic.GiftModeIcon && image != MultiplayerStatic.TradeModeIcon)
                return true;

            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText), typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor))]
    static class DisableTradeCountButtonsForOtherFactions
    {
        static bool Prefix(Rect rect, string label, ref bool __result)
        {
            if (TradingWindow.drawingTrade == null || MpTradeSession.current.NegotiatorFaction == Multiplayer.RealPlayerFaction)
                return true;

            if (label != "0" && label != "M<" && label != "<<" && label != "<" && label != ">" && label != ">>" && label != ">M")
                return true;

            GUI.color = Widgets.InactiveColor;
            Widgets.TextArea(rect, label, true);
            GUI.color = Color.white;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch()]
    static class DisableTradeCountTextBoxForOtherFactions
    {
        static MethodInfo TargetMethod() {
            return typeof(Widgets).GetMethod("TextFieldNumeric", BindingFlags.Public | BindingFlags.Static).MakeGenericMethod(typeof(int));
        }
        static bool Prefix(Rect rect, int val)
        {
            if (TradingWindow.drawingTrade == null || MpTradeSession.current.NegotiatorFaction == Multiplayer.RealPlayerFaction)
                return true;

            GUI.color = Color.white;
            Widgets.TextArea(rect, val.ToString(), true);
            return false;
        }
    }

    [HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonTextWorker))]
    static class MakeCancelTradeButtonRed
    {
        static void Prefix(string label, ref bool __state)
        {
            if (TradingWindow.drawingTrade == null) return;
            if (label != "CancelButton".Translate()) return;

            GUI.color = new Color(1f, 0.3f, 0.35f);
            __state = true;
        }

        static void Postfix(bool __state)
        {
            if (__state)
                GUI.color = Color.white;
        }
    }

    [HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.Close))]
    static class HandleCancelTrade
    {
        static bool Prefix()
        {
            if (TradingWindow.drawingTrade == null) return true;
            TradingWindow.cancelPressed = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.DoesTraderHaveEnoughSilver))]
    static class CaptureTradeOffer
    {
        static void Postfix(TradeDeal __instance)
        {
            if (TradingWindow.drawingTrade is { } window && __instance is MpTradeDeal deal)
            {
                window.offer = deal;
                window.quote = window.CaptureQuote();
            }
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    static class TradeDealExecutePatch
    {
        static bool Prefix(TradeDeal __instance)
        {
            if (TradingWindow.drawingTrade != null)
            {
                var window = TradingWindow.drawingTrade;
                if (window.offer == __instance && window.offer.session.NegotiatorFaction == Multiplayer.RealPlayerFaction &&
                    SyncFieldUtil.FlushSession(window.offer.session) && window.quote != null)
                    window.offer.session.TryExecute(window.quote);
                window.offer = null;
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.Reset))]
    static class TradeDealResetPatch
    {
        static bool Prefix(TradeDeal __instance)
        {
            if (TradingWindow.drawingTrade != null)
            {
                MpTransferableReference.Reset(MpTradeSession.current, MpTradeSession.current.Reset);
                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(TradeUI), nameof(TradeUI.DrawTradeableRow))]
    static class TradeableDrawPatch
    {
        static void Postfix(Tradeable trad, int __state)
        {
            if (trad.CountToTransfer != __state) TradingWindow.drawingTrade?.Edit(trad);
        }

        static void Prefix(Tradeable trad, Rect rect, out int __state)
        {
            __state = trad.CountToTransfer;
            if (TradingWindow.drawingTrade != null)
            {
                if (TradingWindow.drawingTrade.added.TryGetValue(trad, out float added))
                {
                    float alpha = 1f - (Time.time - added);
                    Widgets.DrawRectFast(rect, new Color(0, 0.4f, 0, 0.4f * alpha));
                }
            }
        }
    }

    [HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents))]
    static class HandleToggleGiftMode
    {
        static FieldInfo TradeModeIcon = AccessTools.Field(typeof(Dialog_Trade), nameof(Dialog_Trade.TradeModeIcon));
        static FieldInfo GiftModeIcon = AccessTools.Field(typeof(Dialog_Trade), nameof(Dialog_Trade.GiftModeIcon));

        static MethodInfo ButtonImageWithBG = AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonImageWithBG));
        static MethodInfo ToggleGiftModeMethod = AccessTools.Method(typeof(HandleToggleGiftMode), nameof(ToggleGiftMode));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> e, MethodBase original)
        {
            List<CodeInstruction> insts = new List<CodeInstruction>(e);
            CodeFinder finder = new CodeFinder(original, insts);

            int tradeMode = finder.
                Start().
                Forward(OpCodes.Ldsfld, TradeModeIcon).
                Forward(OpCodes.Call, ButtonImageWithBG);

            insts.Insert(
                tradeMode + 2,
                new CodeInstruction(OpCodes.Call, ToggleGiftModeMethod),
                new CodeInstruction(OpCodes.Brtrue, insts[tradeMode + 1].operand)
            );

            int giftMode = finder.
                Start().
                Forward(OpCodes.Ldsfld, GiftModeIcon).
                Forward(OpCodes.Call, ButtonImageWithBG);

            insts.Insert(
                giftMode + 2,
                new CodeInstruction(OpCodes.Call, ToggleGiftModeMethod),
                new CodeInstruction(OpCodes.Brtrue, insts[giftMode + 1].operand)
            );

            return insts;
        }

        // Returns whether to jump
        static bool ToggleGiftMode()
        {
            if (TradingWindow.drawingTrade == null) return false;
            MpTransferableReference.Reset(MpTradeSession.current, MpTradeSession.current.ToggleGiftMode);
            return true;
        }
    }

    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.CountHeldBy))]
    static class DontShowTraderItemsInGiftMode
    {
        static void Postfix(Transactor trans, ref int __result)
        {
            if (TradingWindow.drawingTrade != null && TradeSession.giftMode && trans == Transactor.Trader)
                __result = 0;
        }
    }

    [HarmonyPatch]
    static class FixTradeSorters
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return MpMethodUtil.GetLambda(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents), lambdaOrdinal: 0);
            yield return MpMethodUtil.GetLambda(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents), lambdaOrdinal: 1);
        }

        static void Prefix(ref bool __state)
        {
            TradingWindow trading = Find.WindowStack.WindowOfType<TradingWindow>();
            if (trading?.preview is { } preview && trading.Selected == preview.session)
            {
                MpTradeSession.SetPreview(preview);
                __state = true;
            }
        }

        static void Finalizer(bool __state)
        {
            if (__state)
                MpTradeSession.SetTradeSession(null);
        }
    }

    // Ensure valid MpTradeSession is used when rendering the 'price'/currency overlay;
    // return "" when session's closed to fix null exceptions when second client closes trade while first has tooltip open
    [HarmonyPatch(typeof(Tradeable), nameof(Tradeable.GetPriceTooltip))]
    static class GetPriceTooltipPatch
    {
        static bool Prefix(Tradeable __instance, ref bool __state, ref string __result)
        {
            if (Multiplayer.Client == null) return true;
            TradingWindow trading = Find.WindowStack.WindowOfType<TradingWindow>();
            if (trading == null || trading.Selected is not { } session ||
                trading.preview?.session != session || !trading.preview.tradeables.Contains(__instance))
            {
                __result = "";
                return false;
            }
            MpTradeSession.SetPreview(trading.preview);
            __state = true;
            return true;
        }

        static void Finalizer(bool __state)
        {
            if (__state)
                MpTradeSession.SetTradeSession(null);
        }
    }

    [HarmonyPatch(typeof(Dialog_Trade), nameof(Dialog_Trade.CacheTradeables))]
    static class CacheTradeablesPatch
    {
        static void Postfix(Dialog_Trade __instance)
        {
            if (TradeSession.giftMode)
                __instance.cachedCurrencyTradeable = null;
        }

        // Replace TradeDeal.get_AllTradeables with TradingWindow.AllTradeables
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> e, MethodBase original)
        {
            List<CodeInstruction> insts = new List<CodeInstruction>(e);
            CodeFinder finder = new CodeFinder(original, insts);

            for (int i = 0; i < 2; i++)
            {
                int getAllTradeables = finder.Forward(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(TradeDeal), nameof(TradeDeal.AllTradeables)));

                insts.RemoveRange(getAllTradeables - 1, 2);
                insts.Insert(getAllTradeables - 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TradingWindow), nameof(TradingWindow.AllTradeables))));
            }

            return insts;
        }
    }

    [HarmonyPatch]
    static class FixAcceptOverTraderSilver
    {
        static MethodBase TargetMethod()
        {
            return MpMethodUtil.GetLambda(typeof(Dialog_Trade), nameof(Dialog_Trade.DoWindowContents), lambdaOrdinal: 2);
        }

        static bool Prefix(ref bool __state)
        {
            if (TradeSession.deal != null || Multiplayer.Client == null) return true;
            var trading = Find.WindowStack.WindowOfType<TradingWindow>();
            if (trading?.offer == null || trading.offer.session != trading.Selected)
                return false;
            TradingWindow.drawingTrade = trading;
            MpTradeSession.SetPreview(trading.offer);
            __state = true;
            return true;
        }

        static void Finalizer(bool __state)
        {
            if (__state)
            {
                TradingWindow.drawingTrade = null;
                MpTradeSession.SetTradeSession(null);
            }
        }
    }

}
