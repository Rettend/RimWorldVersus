using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using Multiplayer.Client.Persistent;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client
{
    public class TransporterLoading : ExposableSession, ITickingSession, ISessionWithTransferables
    {
        public override Map Map => map;

        public Map map;

        public Faction faction;

        public List<CompTransporter> transporters;
        public List<ThingWithComps> pods;
        public List<TransferableOneWay> transferables;

        public bool uiDirty;
        private int groupId = -1;
        private List<int> assigned;

        public override bool IsSessionValid => map != null && faction != null &&
            transporters is { Count: > 0 } && transporters.All(t => t?.parent != null);

        // Used when saving and loading
        public TransporterLoading(Map map) : base(map)
        {
            this.map = map;
        }

        public TransporterLoading(Faction faction, Map map) : base(map)
        {
            this.map = map;
            this.faction = faction;
        }

        public TransporterLoading(Faction faction, Map map, List<CompTransporter> transporters) : this(faction, map)
        {
            this.transporters = transporters;
            groupId = transporters[0].groupID;
            pods = transporters.Select(t => t.parent).ToList();

            AddItems();
        }

        private void AddItems()
        {
            var dialog = new TransporterLoadingProxy(map, transporters);

            // Init code taken from Dialog_LoadTransporters.PostOpen
            dialog.CalculateAndRecacheTransferables();
            if (dialog.CanChangeAssignedThingsAfterStarting && dialog.LoadingInProgressOrReadyToLaunch)
            {
                dialog.SetLoadedItemsToLoad();
                assigned = LiveTransferables.Snapshot(dialog.transferables)?.ToList();
            }

            transferables = dialog.transferables;
        }

        private bool Available => IsSessionValid && transporters.All(t => t.parent.Spawned && t.Map == map &&
            t.groupID == groupId && (groupId < 0 || t.Props.canChangeAssignedThingsAfterStarting) &&
            (t.Shuttle == null || t.Shuttle.ShowLoadingGizmos && !t.Shuttle.Autoload) &&
            (!Factions.PlayerRelations.Active || Factions.CommandTarget.Allowed(t, faction)));

        public void Tick()
        {
            if (!Available || LiveTransferables.MissingPawn(transferables, pawn => pawn.MapHeld == map))
            {
                Remove();
                return;
            }
            if ((Find.TickManager.TicksGame + SessionId) % 120 != 0) return;

            var dialog = new TransporterLoadingProxy(map, transporters);
            dialog.CalculateAndRecacheTransferables();
            LiveTransferables.Refresh(this, ref transferables, dialog.transferables);
            uiDirty = true;
        }

        private bool CanLoadGroup()
        {
            var first = transporters[0].parent;
            var ports = new HashSet<Building>();
            foreach (var t in transporters)
            {
                if (t.parent != first && !map.reachability.CanReach(first.Position, t.parent,
                        PathEndMode.Touch, TraverseParms.For(TraverseMode.PassDoors))) return false;
                if (t.Launchable is not { RequiresFuelingPort: true } launchable) continue;
                if (launchable is CompLaunchable_TransportPod pod)
                {
                    if (!pod.ConnectedToFuelingPort || pod.FuelingPortSource?.parent is not Building port) return false;
                    if (ports.Count == 0)
                        map.floodFiller.FloodFill(port.Position, c => FuelingPortUtility.AnyFuelingPortGiverAt(c, map),
                            c => { ports.Add(FuelingPortUtility.FuelingPortGiverAt(c, map)); });
                    if (!ports.Contains(port)) return false;
                }
                if (t.Shuttle == null && launchable.Refuelable?.HasFuel != true) return false;
            }
            return true;
        }

        private TransporterLoadingProxy CurrentDialog(int[] request)
        {
            if (!LiveTransferables.Unchanged(request, transferables)) return null;
            if (Available && CanLoadGroup())
            {
                var dialog = new TransporterLoadingProxy(map, transporters);
                dialog.CalculateAndRecacheTransferables();
                if (dialog.LoadingInProgressOrReadyToLaunch)
                {
                    dialog.SetLoadedItemsToLoad();
                    if (!LiveTransferables.Unchanged(assigned?.ToArray(), dialog.transferables))
                    {
                        Remove();
                        return null;
                    }
                }
                if (LiveTransferables.Restore(request, dialog.transferables, faction, loading: true))
                {
                    dialog.CountToTransferChanged();
                    return dialog;
                }
                LiveTransferables.Refresh(this, ref transferables, dialog.transferables);
                uiDirty = true;
                return null;
            }
            Remove();
            return null;
        }

        [SyncMethod]
        public void TryAccept(int[] request, bool immobile)
        {
            if (CurrentDialog(request) is { } dialog &&
                dialog.ErrorsRequireConfirmation(TransferableUtility.GetPawnsFromTransferables(dialog.transferables)) == immobile &&
                dialog.TryAccept()) Remove();
        }

        [SyncMethod(debugOnly = true)]
        public void DebugTryLoadInstantly(int[] request)
        {
            if (groupId < 0 && CurrentDialog(request)?.DebugTryLoadInstantly() == true) Remove();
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
            uiDirty = true;
        }

        [SyncMethod]
        public void Remove()
        {
            map.MpComp().sessionManager.RemoveSession(this);
        }

        public override void PostRemoveSession() => MpTransferableReference.Discard(this);

        public void OpenWindow(bool sound = true)
        {
            if (Factions.PlayerRelations.Active && faction != Multiplayer.RealPlayerFaction) return;
            var dialog = PrepareDummyDialog();
            if (!sound)
                dialog.soundAppear = null;

            Find.WindowStack.Add(dialog);
        }

        private TransporterLoadingProxy PrepareDummyDialog()
        {
            return new TransporterLoadingProxy(map, transporters)
            {
                itemsReady = true,
                originalSessionId = SessionId,
                transferables = transferables
            };
        }

        public override void ExposeData()
        {
            base.ExposeData();

            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref groupId, "groupId", -1);
            Scribe_Collections.Look(ref assigned, "assigned", LookMode.Value);
            LiveTransferables.Expose(this, ref transferables);
            Scribe_Collections.Look(ref pods, "transporters", LookMode.Reference);

            if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs)
                transporters = pods?.Select(t => t?.GetComp<CompTransporter>()).ToList();
        }

        public Transferable GetTransferableByThingId(int thingId)
        {
            return transferables.Find(tr => tr.things.Any(t => t.thingIDNumber == thingId));
        }

        public void Notify_CountChanged(Transferable tr)
        {
            uiDirty = true;
        }

        public override bool IsCurrentlyPausing(Map map) => false;

        public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
        {
            if (Factions.PlayerRelations.Active && faction != Multiplayer.RealPlayerFaction) return null;
            return new FloatMenuOption("MpTransportLoadingSession".Translate(), () =>
            {
                SwitchToMapOrWorld(entry.map);
                OpenWindow();
            });
        }
    }

}
