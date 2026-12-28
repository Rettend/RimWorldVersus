using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client
{
    public class CaravanFormingSession : ExposableSession, ITickingSession, ISessionWithTransferables, ISessionWithCreationRestrictions
    {
        public Map map;

        public Faction faction;

        public bool reform;
        public Action onClosed;
        public bool mapAboutToBeRemoved;
        public PlanetTile startingTile = -1;
        public PlanetTile destinationTile = -1;
        public List<TransferableOneWay> transferables;
        public bool autoSelectTravelSupplies;
        public IntVec3? meetingSpot;

        public bool uiDirty;

        public override Map Map => map;

        public override bool IsSessionValid => map != null && faction != null;

        // Used when saving and loading
        private CaravanFormingSession(Map map) : base(map)
        {
            this.map = map;
        }

        public CaravanFormingSession(Faction faction, Map map) : base(map)
        {
            this.map = map;
            this.faction = faction;
        }

        public CaravanFormingSession(Faction faction, Map map, bool reform, Action onClosed, bool mapAboutToBeRemoved, IntVec3? meetingSpot = null) : this(faction, map)
        {
            this.reform = reform;
            this.onClosed = onClosed;
            this.mapAboutToBeRemoved = mapAboutToBeRemoved;
            autoSelectTravelSupplies = !reform && !ModsConfig.IsActive("flangopink.disableautoselecttravelsupplies") &&
                !ModsConfig.IsActive("kopp.caravanitemselectionenhanced");
            this.meetingSpot = meetingSpot;

            // Should this be called from PostAddSession? It would also be called from the other constructor
            // (map only parameter) - do we want that to happen? Is it going to come up?
            AddItems();
        }

        private void AddItems()
        {
            var dialog = new CaravanFormingProxy(sessionId, map, reform, null, mapAboutToBeRemoved, meetingSpot)
            {
                autoSelectTravelSupplies = autoSelectTravelSupplies
            };
            dialog.CalculateAndRecacheTransferables();
            transferables = dialog.transferables;
        }

        public CaravanFormingProxy OpenWindow(bool sound = true)
        {
            var dialog = PrepareDummyDialog();
            if (!sound)
                dialog.soundAppear = null;

            CaravanUIUtility.CreateCaravanTransferableWidgets(
                transferables,
                out dialog.pawnsTransfer,
                out dialog.itemsTransfer,
                out dialog.travelSuppliesTransfer,
                "FormCaravanColonyThingCountTip".Translate(),
                dialog.IgnoreInventoryMode,
                () => dialog.MassCapacity - dialog.MassUsage,
                dialog.AutoStripSpawnedCorpses,
                dialog.CurrentTile,
                mapAboutToBeRemoved
            );

            Find.WindowStack.Add(dialog);

            return dialog;
        }

        internal CaravanFormingProxy PrepareDummyDialog()
        {
            var dialog = new CaravanFormingProxy(sessionId, map, reform, null, mapAboutToBeRemoved, meetingSpot)
            {
                transferables = transferables,
                startingTile = startingTile,
                destinationTile = destinationTile,
                thisWindowInstanceEverOpened = true,
                autoSelectTravelSupplies = autoSelectTravelSupplies,
            };

            return dialog;
        }

        [SyncMethod]
        public void ChooseRoute(PlanetTile destination)
        {
            var dialog = PrepareDummyDialog();
            dialog.autoSelectTravelSupplies = false;
            dialog.Notify_ChoseRoute(destination);

            startingTile = dialog.startingTile;
            destinationTile = dialog.destinationTile;

            Recalculate();
        }

        internal static bool CanReform(Map map, Faction owner)
        {
            if (map == null || owner == null) return false;
            map.PushFaction(owner);
            try { return map.Parent?.GetComponent<FormCaravanComp>()?.CanReformNow() == true; }
            finally { map.PopFaction(); }
        }

        private CaravanFormingProxy CurrentDialog(int[] request)
        {
            if (!IsSessionValid || !Find.Maps.Contains(map))
            {
                Remove();
                return null;
            }

            if (reform && !mapAboutToBeRemoved && !CanReform(map, faction)) return null;

            // A just-flushed pawn edit can also change automatic supplies and escort mechs.
            if (!LiveTransferables.Unchanged(request, transferables))
            {
                RefreshStock();
                return null;
            }

            var dialog = PrepareDummyDialog();
            dialog.autoSelectTravelSupplies = false;
            dialog.CalculateAndRecacheTransferables();
            if (LiveTransferables.Restore(request, dialog.transferables, faction, loading: true))
            {
                var restored = LiveTransferables.Snapshot(dialog.transferables);
                Recalculate(dialog);
                if (LiveTransferables.Unchanged(restored, dialog.transferables)) return dialog;
            }

            RefreshStock();
            return null;
        }

        [SyncMethod]
        public void TryReformCaravan(int[] request, int[] warnings)
        {
            if (reform && CurrentDialog(request) is { } dialog && warnings != null &&
                warnings.SequenceEqual(dialog.Warnings()) && dialog.TryReformCaravan()) Remove();
        }

        [SyncMethod]
        public void TryFormAndSendCaravan(int[] request, int[] warnings)
        {
            if (!reform && CurrentDialog(request) is { } dialog && warnings != null &&
                warnings.SequenceEqual(dialog.Warnings()) && dialog.TryFormAndSendCaravan()) Remove();
        }

        [SyncMethod(debugOnly = true)]
        public void DebugTryFormCaravanInstantly(int[] request)
        {
            if (CurrentDialog(request)?.DebugTryFormCaravanInstantly() == true) Remove();
        }

        public void Tick()
        {
            if (!IsSessionValid || LiveTransferables.MissingPawn(transferables, pawn => pawn.MapHeld == map))
            {
                Remove();
                return;
            }
            if ((Find.TickManager.TicksGame + SessionId) % 120 == 0) RefreshStock();
        }

        private void RefreshStock()
        {
            var dialog = PrepareDummyDialog();
            dialog.transferables = new();
            dialog.AddPawnsToTransferables();
            dialog.AddItemsToTransferables();
            LiveTransferables.Refresh(this, ref transferables, dialog.transferables);
            if (autoSelectTravelSupplies) Recalculate();
            else uiDirty = true;
        }

        [SyncMethod(debugOnly = true)]
        public void SelectEverything()
        {
            foreach (var item in transferables) item.AdjustTo(item.GetMaximumToTransfer());
            Notify_CountChanged(null);
        }

        [SyncMethod]
        public void Reset()
        {
            MpTransferableReference.Discard(this);
            transferables.ForEach(t => t.CountToTransfer = 0);
            Recalculate();
        }

        [SyncMethod]
        public void Cancel()
        {
            Remove();
        }

        private void Remove()
        {
            map.MpComp()?.sessionManager.RemoveSession(this);
        }

        public override void PostRemoveSession()
        {
            MpTransferableReference.Discard(this);
            StopRoutePlanner();
        }

        internal void StopRoutePlanner()
        {
            if (Find.WorldRoutePlanner?.currentFormCaravanDialog is CaravanFormingProxy proxy && proxy.originalSessionId == sessionId)
                Find.WorldRoutePlanner.Stop();
        }

        [SyncMethod]
        public void SetAutoSelectTravelSupplies(bool value)
        {
            if (autoSelectTravelSupplies != value)
            {
                autoSelectTravelSupplies = value;
                Recalculate();
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();

            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref reform, "reform");
            Scribe_Values.Look(ref onClosed, "onClosed");
            Scribe_Values.Look(ref mapAboutToBeRemoved, "mapAboutToBeRemoved");
            Scribe_Values.Look(ref startingTile, "startingTile");
            Scribe_Values.Look(ref destinationTile, "destinationTile");
            Scribe_Values.Look(ref autoSelectTravelSupplies, "autoSelectTravelSupplies");
            Scribe_Values.Look(ref meetingSpot, "meetingSpot");

            LiveTransferables.Expose(this, ref transferables);
        }

        public Transferable GetTransferableByThingId(int thingId)
        {
            return transferables.Find(tr => tr.things.Any(t => t.thingIDNumber == thingId));
        }

        public void Notify_CountChanged(Transferable tr) => Recalculate();

        private void Recalculate()
        {
            Recalculate(PrepareDummyDialog());
            uiDirty = true;
        }

        private void Recalculate(CaravanFormingProxy dialog)
        {
            dialog.autoSelectTravelSupplies = false;
            dialog.Notify_TransferablesChanged();
            if (autoSelectTravelSupplies)
                dialog.SelectApproximateBestTravelSupplies();
        }

        public override bool IsCurrentlyPausing(Map map) => mapAboutToBeRemoved && map == this.map;

        public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
        {
            if (Factions.PlayerRelations.Active && !Factions.CommandTarget.Allowed(faction, Multiplayer.RealPlayerFaction)) return null;
            return new FloatMenuOption("MpCaravanFormingSession".Translate(), () =>
            {
                OpenWindow();
            });
        }

        public bool CanExistWith(Session other) => other is not CaravanFormingSession forming || forming.faction != faction;
    }

}
