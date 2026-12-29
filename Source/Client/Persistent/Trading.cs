using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Multiplayer.Client
{
    public class MpTradeSession : ExposableSession, ISessionWithTransferables, ISessionWithCreationRestrictions, ITickingSession
    {
        public static MpTradeSession current;

        public ITrader trader;
        public Pawn playerNegotiator;
        public bool giftMode;
        public MpTradeDeal deal;
        public bool giftsOnly;

        private Faction owner;
        private Building_CommsConsole console;
        private int negotiatorWait = -1;
        private int traderWait = -1;
        private const int TradeTimeout = 6 * GenDate.TicksPerHour;
        private int idleDeadline = -1;
        internal int lastRefresh = -1;

        public Faction NegotiatorFaction => owner;
        internal bool Visible => owner != null && owner == Multiplayer.RealPlayerFaction;

        public string Label
        {
            get
            {
                if (trader is Pawn pawn)
                    return pawn.Faction?.Name ?? pawn.LabelShort;
                return trader.TraderName;
            }
        }

        public override Map Map => playerNegotiator?.Map;

        public override bool IsSessionValid => trader != null && playerNegotiator != null && owner != null;

        public MpTradeSession(Map _) : base(null) { }

        private MpTradeSession(ITrader trader, Pawn playerNegotiator, bool giftMode) : base(null)
        {
            this.trader = trader;
            this.playerNegotiator = playerNegotiator;
            owner = playerNegotiator.Faction;
            this.giftMode = giftMode;
            giftsOnly = giftMode;
            Renew();
        }

        internal static bool TraderBusy(Job job)
        {
            ITrader target = job.def == JobDefOf.TradeWithPawn ? job.targetA.Thing as Pawn :
                job.def == JobDefOf.UseCommsConsole ? job.commTarget as TradeShip : null;
            return target != null && Multiplayer.WorldComp.trading.Any(t => t.trader == target);
        }

        internal static void ShowBusy() =>
            Messages.Message("MpVersusTraderBusy".Translate(), MessageTypeDefOf.RejectInput, historical: false);

        internal static void ShowChangedOffer() =>
            Messages.Message("MpVersusTradeChanged".Translate(), MessageTypeDefOf.RejectInput, historical: false);

        public bool CanExistWith(Session other)
        {
            if (other is not MpTradeSession otherTrade)
                return true;

            if (otherTrade.trader == trader)
                return false;

            if (trader is Settlement or Caravan && otherTrade.trader is Settlement or Caravan &&
                TravelGroups.Of(playerNegotiator.GetCaravan()) is { } group &&
                group.Members.Contains(otherTrade.playerNegotiator.GetCaravan())) return false;

            if (otherTrade.playerNegotiator == playerNegotiator)
                return false;

            return true;
        }

        public static MpTradeSession TryCreate(ITrader trader, Pawn playerNegotiator, bool giftMode)
        {
            MpTradeSession session = new MpTradeSession(trader, playerNegotiator, giftMode);
            // Return null if there was a conflicting session
            if (!Multiplayer.WorldComp.sessionManager.AddSession(session))
                return null;

            var map = session.Map;
            map.PushFaction(session.owner);
            try
            {
                CancelTradeDealReset.cancel = true;
                SetTradeSession(session);

                TradeSession.deal = session.deal = new MpTradeDeal(session);

                Thing permSilver = ThingMaker.MakeThing(ThingDefOf.Silver, null);
                permSilver.stackCount = 0;
                session.deal.permanentSilver = permSilver;
                session.deal.Recache();
                session.StartWaitingJobs();
            }
            catch
            {
                Multiplayer.WorldComp.RemoveTradeSession(session);
                throw;
            }
            finally
            {
                SetTradeSession(null);
                CancelTradeDealReset.cancel = false;
                map.PopFaction();
            }

            return session;
        }

        private void StartWaitingJobs()
        {
            if (!playerNegotiator.Spawned) return;
            console = playerNegotiator.CurJob?.targetA.Thing as Building_CommsConsole;
            negotiatorWait = Wait(playerNegotiator);
            if (trader is Pawn pawn)
                traderWait = Wait(pawn);
        }

        private static int Wait(Pawn pawn)
        {
            var job = JobMaker.MakeJob(JobDefOf.Wait, TradeTimeout);
            int id = job.loadID;
            pawn.jobs.StartJob(job, JobCondition.InterruptForced, cancelBusyStances: false);
            return id;
        }

        private static bool Waiting(Pawn pawn, int id) =>
            pawn?.Spawned == true && pawn.CurJobDef == JobDefOf.Wait && pawn.CurJob.loadID == id;

        private static void Release(Pawn pawn, int id)
        {
            if (Waiting(pawn, id))
                pawn.jobs.EndCurrentJob(JobCondition.Succeeded, startNewJob: false);
        }

        private static bool Interrupted(Pawn pawn) =>
            pawn.DestroyedOrNull() || pawn.Dead || pawn.Downed || pawn.Drafted || pawn.InMentalState || pawn.IsPrisoner ||
            pawn.Spawned && (pawn.needs?.food?.CurCategory >= HungerCategory.UrgentlyHungry ||
                             pawn.needs?.rest?.CurCategory >= RestCategory.VeryTired ||
                             pawn.Position.GetDangerFor(pawn, pawn.Map) == Danger.Deadly);

        private static bool Leaving(Pawn pawn)
        {
            var lord = pawn.GetLord();
            return lord?.CurLordToil is LordToil_ExitMap or LordToil_ExitMapAndEscortCarriers or LordToil_ExitMapTraderFighting ||
                lord?.LordJob is LordJob_VisitColony visit && visit.exitSubgraph?.lordToils.Contains(lord.CurLordToil) == true;
        }

        private void Renew() => idleDeadline = Find.TickManager.TicksGame + TradeTimeout;

        public bool ShouldCancel()
        {
            if (idleDeadline < 0) Renew();
            if (!IsSessionValid || Persistent.TradeTerms.Expired(Find.TickManager.TicksGame, idleDeadline,
                    negotiatorWait < 0 ? null : playerNegotiator.CurJob?.startTick, TradeTimeout) ||
                Interrupted(playerNegotiator) || playerNegotiator.Faction != owner ||
                !trader.CanTradeNow || !giftsOnly && !playerNegotiator.CanTradeWith(trader.Faction, trader.TraderKind))
                return true;

            if (negotiatorWait < 0)
            {
                var caravan = playerNegotiator.GetCaravan();
                if (caravan == null || !caravan.Spawned || caravan.Faction != owner) return true;
                if (trader is Caravan { Spawned: false } met && PlayerRelations.Active)
                {
                    var meeting = Multiplayer.WorldComp.worldDialogs.Find(d => d.MeetingTrader == met);
                    return meeting == null || !meeting.Valid || meeting.caravan != caravan && TravelTrade.Meeting(caravan) != meeting;
                }
                if (trader is not Settlement settlement) return false;
                if (!giftsOnly) return CaravanVisitUtility.SettlementVisitedNow(caravan) != settlement;
                return caravan.pather.Moving || caravan.Tile != settlement.Tile ||
                    !CaravanArrivalAction_OfferGifts.CanOfferGiftsTo(caravan, settlement);
            }

            if (!Waiting(playerNegotiator, negotiatorWait) || !Find.Maps.Contains(Map))
                return true;

            if (trader is Pawn pawn)
                return Interrupted(pawn) || pawn.mindState.traderDismissed || Leaving(pawn) ||
                    !Waiting(pawn, traderWait) || pawn.Map != Map ||
                    pawn.Position.DistanceToSquared(playerNegotiator.Position) > 4;

            if (trader is TradeShip ship && (ship.Map != Map || !Map.passingShipManager.passingShips.Contains(ship) || console == null))
                return true;

            return console != null && (!console.Spawned || console.Map != Map || console.Faction != owner ||
                !console.CanUseCommsNow || console.InteractionCell != playerNegotiator.Position ||
                !playerNegotiator.health.capacities.CapableOf(PawnCapacityDefOf.Talking));
        }

        [SyncMethod]
        public void TryExecute(int[] quote)
        {
            if (ShouldCancel())
            {
                Multiplayer.WorldComp.RemoveTradeSession(this);
                return;
            }

            try
            {
                SetTradeSession(this);
                deal.RebuildStock(executing: true);
                if (!Persistent.TradeTerms.Matches(quote, deal.Quote()))
                {
                    if (TickPatch.currentExecutingCmdIssuedBySelf) ShowChangedOffer();
                    return;
                }
                if (deal.TryExecute(out bool traded))
                {
                    if (traded) TravelTrade.Refresh(playerNegotiator.GetCaravan());
                    Multiplayer.WorldComp.RemoveTradeSession(this);
                }
            }
            finally
            {
                SetTradeSession(null);
            }
        }

        [SyncMethod]
        public void Reset()
        {
            if (ShouldCancel()) return;
            Renew();
            Persistent.MpTransferableReference.Discard(this);
            deal.tradeables.ForEach(t => t.ForceTo(0));
            deal.revision++;
        }

        [SyncMethod]
        public void ToggleGiftMode()
        {
            if (giftsOnly || trader.TradeCurrency == TradeCurrency.Favor || ShouldCancel()) return;
            giftMode = !giftMode;
            Reset();
            try
            {
                SetTradeSession(this);
                deal.Recache();
            }
            finally { SetTradeSession(null); }
        }

        public static void SetTradeSession(MpTradeSession session) => SetContext(session, null);

        internal static void SetPreview(MpTradeDeal preview) => SetContext(preview.session, preview);

        private static void SetContext(MpTradeSession session, MpTradeDeal preview)
        {
            SyncSessionWithTransferablesMarker.DrawnSessionWithTransferables = preview == null ? session : null;
            current = session;
            TradeSession.trader = session?.trader;
            TradeSession.playerNegotiator = session?.playerNegotiator;
            TradeSession.giftMode = session?.giftMode ?? false;
            TradeSession.deal = preview ?? session?.deal;
        }

        public void OpenWindow(bool sound = true)
        {
            if (!Visible) return;
            int tab = Multiplayer.WorldComp.trading.IndexOf(this);
            if (tab < 0) return;
            if (Find.WindowStack.IsOpen<TradingWindow>())
            {
                Find.WindowStack.WindowOfType<TradingWindow>().selectedTab = tab;
            }
            else
            {
                TradingWindow window = new TradingWindow() { selectedTab = tab };
                if (!sound)
                    window.soundAppear = null;
                Find.WindowStack.Add(window);
            }
        }

        public void CloseWindow(bool sound = true)
        {
            if (Visible && Find.WindowStack.WindowOfType<TradingWindow>()?.Selected == this)
                Find.WindowStack.TryRemove(typeof(TradingWindow), doCloseSound: sound);
        }

        public void Tick()
        {
            var map = Map;
            map.PushFaction(owner);
            try
            {
                if (ShouldCancel())
                {
                    Multiplayer.WorldComp.RemoveTradeSession(this);
                    return;
                }

                int tick = Find.TickManager.TicksGame;
                if (!Persistent.TradeTerms.RefreshDue(tick, lastRefresh, deal.ShouldRecache)) return;
                SetTradeSession(this);
                try { deal.Recache(); }
                finally { SetTradeSession(null); }
            }
            finally
            {
                map.PopFaction();
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();

            ILoadReferenceable trader = (ILoadReferenceable)this.trader;
            Scribe_References.Look(ref trader, "trader");
            this.trader = (ITrader)trader;

            Scribe_References.Look(ref playerNegotiator, "playerNegotiator");
            Scribe_References.Look(ref owner, "owner");
            Scribe_References.Look(ref console, "console");
            Scribe_Values.Look(ref negotiatorWait, "negotiatorWait", -1);
            Scribe_Values.Look(ref traderWait, "traderWait", -1);
            Scribe_Values.Look(ref idleDeadline, "idleDeadline", -1);
            Scribe_Values.Look(ref lastRefresh, "lastRefresh", -1);
            Scribe_Values.Look(ref giftMode, "giftMode");
            Scribe_Values.Look(ref giftsOnly, "giftsOnly");

            Scribe_Deep.Look(ref deal, "tradeDeal", this);

            if (Scribe.mode == LoadSaveMode.PostLoadInit && IsSessionValid)
                Multiplayer.WorldComp.trading.AddDistinct(this);
        }

        public Transferable GetTransferableByThingId(int thingId)
        {
            return deal.tradeables.Find(t => t.thingsColony.Any(x => x.thingIDNumber == thingId) ||
                t.thingsTrader.Any(x => x.thingIDNumber == thingId));
        }

        public void Notify_CountChanged(Transferable tr)
        {
            if (tr is not Tradeable row || ShouldCancel()) return;
            Renew();
            SetTradeSession(this);
            try
            {
                int count = row.Interactive && row.TraderWillTrade ? row.ClampAmount(row.CountToTransfer) : 0;
                if (count == row.CountToTransfer) return;
                row.ForceTo(count);
                Persistent.MpTransferableReference.Discard(this, t => t == row);
            }
            finally { SetTradeSession(null); }
        }

        public override bool IsCurrentlyPausing(Map map) => trader is Caravan && map == Map;

        public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
        {
            if (!Visible || playerNegotiator?.Map != entry.map)
                return null;

            return new FloatMenuOption("MpTradingSession".Translate(), () =>
            {
                SwitchToMapOrWorld(entry.map);
                CameraJumper.TryJumpAndSelect(playerNegotiator);
                OpenWindow();
            });
        }

        public override void PostAddSession() => Multiplayer.WorldComp.trading.Add(this);

        public override void PostRemoveSession()
        {
            Persistent.MpTransferableReference.Discard(this);
            Release(playerNegotiator, negotiatorWait);
            Release(trader as Pawn, traderWait);
            var index = Multiplayer.WorldComp.trading.IndexOf(this);
            if (index < 0) return;
            Multiplayer.WorldComp.trading.RemoveAt(index);
            Find.WindowStack?.WindowOfType<TradingWindow>()?.Notify_RemovedSession(index);
        }
    }


    public class MpTradeDeal : TradeDeal, IExposable
    {
        public MpTradeSession session;

        internal int revision;

        public HashSet<Thing> recacheThings = new HashSet<Thing>();
        public bool recacheColony;
        public bool recacheTrader;
        public bool ShouldRecache => recacheColony || recacheTrader || recacheThings.Count > 0;

        public Thing permanentSilver;

        public MpTradeDeal(MpTradeSession session)
        {
            this.session = session;
        }

        private static readonly MethodInfo clone = AccessTools.Method(typeof(object), "MemberwiseClone");

        internal MpTradeDeal CreatePreview()
        {
            // Dialog_Trade writes currency and initializes prices even on a repaint.
            var view = (MpTradeDeal)MemberwiseClone();
            view.tradeables = new List<Tradeable>(tradeables.Count);
            view.cannotSellReasons = new List<string>(cannotSellReasons);
            view.recacheThings = new HashSet<Thing>();
            foreach (var row in tradeables)
            {
                var copy = (Tradeable)clone.Invoke(row, null);
                copy.thingsColony = new List<Thing>(row.thingsColony);
                copy.thingsTrader = new List<Thing>(row.thingsTrader);
                view.tradeables.Add(copy);
            }
            return view;
        }

        public void Recache() => RebuildStock(executing: false);

        internal void RebuildStock(bool executing)
        {
            session.lastRefresh = Find.TickManager.TicksGame;
            var previous = tradeables;
            tradeables = new List<Tradeable>();
            cannotSellReasons.Clear();
            if (!session.giftMode)
                AddToTradeables(permanentSilver, Transactor.Trader);
            AddAllTradeables();

            var rows = new Dictionary<Thing, Tradeable>();
            foreach (var row in tradeables)
            {
                bool Invalid(Thing t) => t.DestroyedOrNull() || t != permanentSilver && t.stackCount <= 0 || !rows.TryAdd(t, row);
                row.thingsColony.RemoveAll(Invalid);
                row.thingsTrader.RemoveAll(Invalid);
            }
            tradeables.RemoveAll(t => t.IsThing && t.thingsColony.Count + t.thingsTrader.Count == 0);

            // Match on the side supplying the goods. A split row must never inherit the same order twice.
            foreach (var old in previous)
            {
                if (!old.IsThing || old.CountToTransfer == 0) continue;
                var source = old.CountToTransferToSource > 0 ? old.thingsTrader : old.thingsColony;
                foreach (var thing in source)
                {
                    if (thing == null || !rows.TryGetValue(thing, out var row)) continue;
                    var current = old.CountToTransferToSource > 0 ? row.thingsTrader : row.thingsColony;
                    if (!current.Contains(thing)) continue;
                    if (row.Interactive && row.TraderWillTrade && row.CountToTransfer == 0)
                    {
                        int count = row.ClampAmount(old.CountToTransfer);
                        if (row is Tradeable_Pawn && !source.Take(System.Math.Abs(count)).SequenceEqual(current.Take(System.Math.Abs(count))))
                            break;
                        row.ForceTo(count);
                    }
                    break;
                }
            }

            // Keep the objects watched by the count editor, but never their cached prices.
            var reuse = new Dictionary<Thing, Tradeable>();
            foreach (var old in previous)
                if ((old.FirstThingTrader ?? old.FirstThingColony) is { } first)
                    reuse[first] = old;
            for (int i = 0; i < tradeables.Count; ++i)
            {
                var row = tradeables[i];
                if ((row.FirstThingTrader ?? row.FirstThingColony) is not { } first ||
                    !reuse.TryGetValue(first, out var old) || old.GetType() != row.GetType()) continue;
                old.thingsColony = row.thingsColony;
                old.thingsTrader = row.thingsTrader;
                if (old.CountToTransfer != row.CountToTransfer) old.ForceTo(row.CountToTransfer);
                tradeables[i] = old;
            }

            Persistent.MpTransferableReference.Discard(session, t => !tradeables.Contains(t));
            // Vanilla prices are lazy. Execution must price the fresh stock on every peer.
            foreach (var row in tradeables)
            {
                if (!row.IsThing) continue;
                row.pricePlayerBuy = row.pricePlayerSell = -1f;
                row.priceGain_DrugBonus = row.priceGain_AnimalProduceBonus = 0;
                if (executing || row.CountToTransfer != 0) row.InitPriceDataIfNeeded();
            }
            UpdateCurrencyCount();
            revision++;
            recacheThings.Clear();
            recacheColony = recacheTrader = false;
        }

        public int[] Quote()
        {
            var quote = new List<int> { session.giftMode ? 1 : 0 };
            if (session.giftMode)
                quote.Add(FactionGiftUtility.GetGoodwillChange(tradeables, session.trader.Faction));
            else
            {
                var currency = CurrencyTradeable;
                quote.Add(currency.CountToTransfer);
                // Vanilla allows explicitly confirming a sale for less than its full price.
                quote.Add(currency.ClampAmount(currency.CountToTransfer));
            }
            foreach (var row in tradeables)
            {
                if (row.CountToTransfer == 0 || !row.Interactive) continue;
                var buying = row.CountToTransferToSource > 0;
                var source = buying ? row.thingsTrader : row.thingsColony;
                quote.Add(row.CountToTransfer);
                if (!Persistent.LiveTransferables.Append(quote, source,
                        buying ? row.CountToTransferToSource : row.CountToTransferToDestination)) return null;
            }
            return quote.ToArray();
        }

        public void ExposeData()
        {
            bool dirty = ShouldRecache;
            Scribe_Values.Look(ref dirty, "dirty");
            if (Scribe.mode == LoadSaveMode.LoadingVars) recacheColony = dirty;
            Scribe_Deep.Look(ref permanentSilver, "permanentSilver");
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                if (tradeables.RemoveAll(t => t.IsThing && t.thingsColony.All(x => x.Destroyed) && t.thingsTrader.All(x => x.Destroyed)) > 0)
                    Persistent.MpTransferableReference.Discard(session, t => !tradeables.Contains(t));
                revision++;
            }
            Scribe_Collections.Look(ref tradeables, "tradeables", LookMode.Deep);
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.Reset))]
    static class CancelTradeDealReset
    {
        public static bool cancel;

        static bool Prefix() => !cancel && Scribe.mode != LoadSaveMode.LoadingVars;
    }

    [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
    static class CancelDialogTrade
    {
        static bool Prefix(Window window)
        {
            if (window is Dialog_Trade && (Multiplayer.ExecutingCmds || Multiplayer.Ticking))
                return false;

            return true;
        }
    }

    [HarmonyPatch(typeof(Dialog_Trade), MethodType.Constructor)]
    [HarmonyPatch(new[] { typeof(Pawn), typeof(ITrader), typeof(bool) })]
    static class DialogTradeCtorPatch
    {
        static bool Prefix(Pawn playerNegotiator, ITrader trader, bool giftsOnly)
        {
            if (Multiplayer.ExecutingCmds || Multiplayer.Ticking)
            {
                bool requested = playerNegotiator.CurJob?.loadID == SyncMethods.tradeJobStartedByMe ||
                    (trader is Settlement or Caravan) && TickPatch.currentExecutingCmdIssuedBySelf;
                if (requested) SyncMethods.tradeJobStartedByMe = -1;
                var trade = MpTradeSession.TryCreate(trader, playerNegotiator, giftsOnly);
                if (requested && trade == null)
                    MpTradeSession.ShowBusy();
                else if (trade != null && (requested && (trader is Caravan || playerNegotiator.Map == Find.CurrentMap) ||
                    trader is Settlement && Find.World.renderer.wantedMode == WorldRenderMode.Planet &&
                    playerNegotiator.Faction == Multiplayer.RealPlayerFaction))
                    trade.OpenWindow();

                return false;
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(IncidentWorker_TraderCaravanArrival), nameof(IncidentWorker_TraderCaravanArrival.TryExecuteWorker))]
    static class ArriveAtCenter
    {
        static void Prefix(IncidentParms parms)
        {
            //if (MpVersion.IsDebug && Prefs.DevMode)
            //    parms.spawnCenter = (parms.target as Map).Center;
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.TryExecute))]
    static class NullCheckDialogTrade
    {
        static IEnumerable<CodeInstruction> Transpiler(ILGenerator gen, IEnumerable<CodeInstruction> e)
        {
            List<CodeInstruction> insts = new List<CodeInstruction>(e);
            LocalBuilder local = gen.DeclareLocal(typeof(Dialog_Trade));

            for (int i = 0; i < insts.Count; i++)
            {
                CodeInstruction inst = insts[i];
                yield return inst;

                if (inst.opcode == OpCodes.Callvirt && ((MethodInfo)inst.operand).Name == nameof(WindowStack.WindowOfType))
                {
                    Label label = gen.DefineLabel();
                    insts[i + 2].labels.Add(label);

                    yield return new CodeInstruction(OpCodes.Stloc, local);
                    yield return new CodeInstruction(OpCodes.Ldloc, local);
                    yield return new CodeInstruction(OpCodes.Brfalse, label);
                    yield return new CodeInstruction(OpCodes.Ldloc, local);
                }
            }
        }
    }

    [HarmonyPatch(typeof(Reachability), nameof(Reachability.ClearCache))]
    static class ReachabilityChanged
    {
        static void Postfix(Reachability __instance)
        {
            if (Multiplayer.Ticking || Multiplayer.ExecutingCmds)
                Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.map);
        }
    }

    [HarmonyPatch(typeof(Area_Home), nameof(Area_Home.Set))]
    static class AreaHomeChanged
    {
        static void Postfix(Area_Home __instance)
        {
            if (Multiplayer.Ticking || Multiplayer.ExecutingCmds)
                Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.Map);
        }
    }

    [HarmonyPatch]
    static class HaulDestinationChanged
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(HaulDestinationManager), nameof(HaulDestinationManager.AddHaulDestination));
            yield return AccessTools.Method(typeof(HaulDestinationManager), nameof(HaulDestinationManager.RemoveHaulDestination));
            yield return AccessTools.Method(typeof(HaulDestinationManager), nameof(HaulDestinationManager.SetCellFor));
            yield return AccessTools.Method(typeof(HaulDestinationManager), nameof(HaulDestinationManager.ClearCellFor));
        }
        static void Postfix(HaulDestinationManager __instance)
        {
            if (Multiplayer.Ticking || Multiplayer.ExecutingCmds)
                Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.map);
        }
    }

    [HarmonyPatch(typeof(CompRottable), nameof(CompRottable.StageChanged))]
    static class RottableStageChanged
    {
        static void Postfix(CompRottable __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.parent.Map);
        }
    }

    [HarmonyPatch]
    static class ListerThingsChangedItem
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ListerThings), nameof(ListerThings.Add));
            yield return AccessTools.Method(typeof(ListerThings), nameof(ListerThings.Remove));
        }
        static void Postfix(ListerThings __instance, Thing t)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            if (t.def.category == ThingCategory.Item && ListerThings.EverListable(t.def, __instance.use))
                Multiplayer.WorldComp.DirtyColonyTradeForMap(t.Map);
        }
    }

    [HarmonyPatch]
    static class PawnDownedStateChanged
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.MakeDowned));
            yield return AccessTools.Method(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.MakeUndowned));
        }
        static void Postfix(Pawn_HealthTracker __instance)
        {
            if (Multiplayer.Ticking || Multiplayer.ExecutingCmds)
                Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.pawn.Map);
        }
    }

    [HarmonyPatch(typeof(CompPowerTrader))]
    [HarmonyPatch(nameof(CompPowerTrader.PowerOn), MethodType.Setter)]
    static class OrbitalTradeBeaconPowerChanged
    {
        static void Postfix(CompPowerTrader __instance, bool value)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            if (__instance.parent is not Building_OrbitalTradeBeacon) return;
            if (value != __instance.powerOnInt) return;
            if (!Multiplayer.WorldComp.trading.Any(t => t.trader is TradeShip)) return;

            // For trade ships
            Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.parent.Map);
        }
    }

    [HarmonyPatch(typeof(Thing))]
    [HarmonyPatch(nameof(Thing.HitPoints), MethodType.Setter)]
    static class ThingHitPointsChanged
    {
        static void Prefix(Thing __instance, int value, ref bool __state)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            __state = __instance.def.category == ThingCategory.Item && value != __instance.hitPointsInt;
        }

        static void Postfix(Thing __instance, bool __state)
        {
            if (__state)
                Multiplayer.WorldComp.DirtyTradeForSpawnedThing(__instance);
        }
    }

    [HarmonyPatch]
    static class ThingOwner_ChangedPatch
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ThingOwner), nameof(ThingOwner.NotifyAdded));
            yield return AccessTools.Method(typeof(ThingOwner), nameof(ThingOwner.NotifyAddedAndMergedWith));
            yield return AccessTools.Method(typeof(ThingOwner), nameof(ThingOwner.NotifyRemoved));
        }
        static void Postfix(ThingOwner __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;

            if (__instance.owner is Pawn_InventoryTracker inv)
            {
                ITrader trader = null;

                if (inv.pawn.GetLord()?.LordJob is LordJob_TradeWithColony lordJob)
                    // Carrier inventory changed
                    trader = lordJob.lord.ownedPawns.FirstOrDefault(p => p.GetTraderCaravanRole() == TraderCaravanRole.Trader);
                else if (inv.pawn.trader != null)
                    // Trader inventory changed
                    trader = inv.pawn;

                if (trader != null)
                    Multiplayer.WorldComp.DirtyTraderTradeForTrader(trader);
            }
            else if (__instance.owner is Settlement_TraderTracker trader)
            {
                Multiplayer.WorldComp.DirtyTraderTradeForTrader(trader.settlement);
            }
            else if (__instance.owner is TradeShip ship)
            {
                Multiplayer.WorldComp.DirtyTraderTradeForTrader(ship);
            }
        }
    }

    [HarmonyPatch]
    static class Lord_TradeChanged
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Lord), nameof(Lord.AddPawn));
            yield return AccessTools.Method(typeof(Lord), nameof(Lord.Notify_PawnLost));
        }
        static void Postfix(Lord __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;

            if (__instance.LordJob is LordJob_TradeWithColony)
            {
                // Chattel changed
                ITrader trader = __instance.ownedPawns.FirstOrDefault(p => p.GetTraderCaravanRole() == TraderCaravanRole.Trader);
                Multiplayer.WorldComp.DirtyTraderTradeForTrader(trader);
            }
            else if (__instance.LordJob is LordJob_PrisonBreak)
            {
                // Prisoners in a break can't be sold
                Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.Map);
            }
        }
    }

    [HarmonyPatch]
    static class MentalStateChanged
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(MentalStateHandler), nameof(MentalStateHandler.TryStartMentalState));
            yield return AccessTools.Method(typeof(MentalStateHandler), nameof(MentalStateHandler.ClearMentalStateDirect));
        }
        static void Postfix(MentalStateHandler __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;

            // Pawns in a mental state can't be sold
            Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.pawn.Map);
        }
    }

    [HarmonyPatch(typeof(JobDriver), nameof(JobDriver.Notify_Starting))]
    static class JobExitMapStarted
    {
        static void Postfix(JobDriver __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;

            if (__instance.job.exitMapOnArrival)
            {
                // Prisoners exiting the map can't be sold
                Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.pawn.Map);
            }
        }
    }

    [HarmonyPatch(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.TraderTrackerTick))]
    static class DontDestroyStockWhileTrading
    {
        static bool Prefix(Settlement_TraderTracker __instance)
        {
            return Multiplayer.Client == null || Multiplayer.WorldComp.trading.All(s => s.trader != __instance.settlement);
        }
    }

    [HarmonyPatch(typeof(MapPawns), nameof(MapPawns.DoListChangedNotifications))]
    static class MapPawnsChanged
    {
        static void Postfix(MapPawns __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            Multiplayer.WorldComp.DirtyColonyTradeForMap(__instance.map);
        }
    }

    [HarmonyPatch(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.RecalculateLifeStageIndex))]
    static class PawnLifeStageChanged
    {
        static void Postfix(Pawn_AgeTracker __instance)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            if (!__instance.pawn.Spawned) return;

            Multiplayer.WorldComp.DirtyTradeForSpawnedThing(__instance.pawn);
        }
    }

    [HarmonyPatch(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.AgeTickInterval))]
    static class PawnAgeChanged
    {
        static void Prefix(Pawn_AgeTracker __instance, ref int __state)
        {
            __state = __instance.AgeBiologicalYears;
        }

        static void Postfix(Pawn_AgeTracker __instance, int __state)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;
            if (__state == __instance.AgeBiologicalYears) return;

            // todo?
        }
    }

    [HarmonyPatch(typeof(TransferableUtility), nameof(TransferableUtility.TransferAsOne))]
    static class TransferAsOneAgeCheck_Patch
    {
        static MethodInfo AgeBiologicalFloat = AccessTools.PropertyGetter(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.AgeBiologicalYearsFloat));
        static MethodInfo AgeBiologicalInt = AccessTools.PropertyGetter(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.AgeBiologicalYears));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> insts)
        {
            foreach (var inst in insts)
            {
                if (inst.operand as MethodInfo == AgeBiologicalFloat)
                {
                    yield return new CodeInstruction(OpCodes.Callvirt, AgeBiologicalInt);
                    yield return new CodeInstruction(OpCodes.Conv_R4);
                    continue;
                }

                yield return inst;
            }
        }
    }

    [HarmonyPatch(typeof(TradeDeal), nameof(TradeDeal.InSellablePosition))]
    static class InSellablePositionPatch
    {
        // todo actually handle this
        static void Postfix(Thing t, ref bool __result, ref string reason)
        {
            if (!Multiplayer.Ticking && !Multiplayer.ExecutingCmds) return;

            //__result = t.Spawned;
            //reason = null;
        }
    }
}
