using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Persistent;

public class MapPortalSession : ExposableSession, ITickingSession, ISessionWithTransferables, ISessionWithCreationRestrictions
{
    public MapPortal portal;
    public Faction owner;
    internal bool Visible => !Factions.PlayerRelations.Active || owner == Multiplayer.RealPlayerFaction;
    public List<TransferableOneWay> transferables;

    private List<int> loading;
    public override Map Map { get; }

    public override bool IsSessionValid => portal != null && (owner != null || !Factions.PlayerRelations.Active);

    public MapPortalSession(Map map) : base(map) => Map = map;

    public static MapPortalSession Of(MapPortal portal)
    {
        var session = new MapPortalSession(portal.Map)
        {
            portal = portal,
            owner = TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer,
        };
        session.transferables = session.CurrentDialog().transferables;
        session.loading = LiveTransferables.Snapshot(portal.leftToLoad ?? [])?.ToList();
        if (session.loading == null || !LiveTransferables.Restore(session.loading.ToArray(), session.transferables, session.owner))
            return null;
        return session;
    }

    private MapPortalProxy CurrentDialog()
    {
        var dialog = new MapPortalProxy(portal);
        // Vanilla seeds the dialog with the portal's live rows and mutates them while adding items.
        var active = portal.leftToLoad;
        portal.leftToLoad = null;
        try { dialog.CalculateAndRecacheTransferables(); }
        finally { portal.leftToLoad = active; }
        return dialog;
    }

    private bool Available => portal?.Spawned == true && portal.Map == Map &&
        (!Factions.PlayerRelations.Active || Factions.CommandTarget.Allowed(portal, owner) &&
            !Map.lordManager.lords.Any(l => l.LordJob is LordJob_LoadAndEnterPortal job && job.portal == portal && l.faction != owner));

    public void Tick()
    {
        if (!Available || LiveTransferables.MissingPawn(transferables, pawn => pawn.MapHeld == Map))
            Remove();
    }

    public override bool IsCurrentlyPausing(Map map) => map == Map;

    public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
    {
        if (!Visible || entry.map != Map)
            return null;

        return new FloatMenuOption("MpMapPortalSession".Translate(portal?.Label), () =>
        {
            SwitchToMapOrWorld(Map);
            OpenWindow();
        });
    }

    public static void OpenOrCreateSession(MapPortal portal)
    {
        if (portal?.Spawned != true) return;
        var session = portal.Map.MpComp().sessionManager.AllSessions
            .OfType<MapPortalSession>()
            .FirstOrDefault(s => s.portal == portal);
        if (session == null)
            CreateSession(portal);
        else
            session.OpenWindow();
    }

    [SyncMethod]
    private static void CreateSession(MapPortal portal)
    {
        if (portal?.Spawned != true || Factions.PlayerRelations.Active &&
            !Factions.PlayerRelations.Player(TickPatch.currentExecutingCmdFaction)) return;
        var map = portal.Map;
        var manager = map.MpComp().sessionManager;
        var session = manager.GetFirstOfType<MapPortalSession>(s => s.portal == portal);
        if (session == null)
        {
            session = Of(portal);
            if (session == null || !session.Available || !manager.AddSession(session)) return;
        }
        if (MP.IsExecutingSyncCommandIssuedBySelf)
            session.OpenWindow();
    }

    [SyncMethod]
    public void TryAccept(int[] request)
    {
        if (!Available || !portal.IsEnterable(out _) || !LiveTransferables.Unchanged(request, transferables) ||
            !LiveTransferables.Unchanged(loading?.ToArray(), portal.leftToLoad ?? []))
        {
            Remove();
            return;
        }

        var dialog = CurrentDialog();
        if (!LiveTransferables.Restore(request, dialog.transferables, owner) || dialog.TryAccept())
            Remove();
    }

    public override void PostRemoveSession() => MpTransferableReference.Discard(this);

    [SyncMethod]
    public void Reset()
    {
        MpTransferableReference.Discard(this);
        transferables.ForEach(t => t.CountToTransfer = 0);
    }

    [SyncMethod]
    public void Remove() => Map.MpComp().sessionManager.RemoveSession(this);

    public void OpenWindow(bool sound = true)
    {
        if (!Visible)
        {
            Messages.Message("MpVersusPortalBusy".Translate(), MessageTypeDefOf.RejectInput);
            return;
        }
        var dialog = PrepareDummyDialog();
        if (!sound)
            dialog.soundAppear = null;

        Find.WindowStack.Add(dialog);
    }

    private MapPortalProxy PrepareDummyDialog()
    {
        return new MapPortalProxy(portal)
        {
            itemsReady = true,
            sessionId = SessionId,
            transferables = transferables,
        };
    }

    public override void ExposeData()
    {
        base.ExposeData();

        Scribe_Collections.Look(ref transferables, "transferables", LookMode.Deep);
        Scribe_Collections.Look(ref loading, "loading", LookMode.Value);
        Scribe_References.Look(ref portal, "portal");
        Scribe_References.Look(ref owner, "owner");
    }

    public Transferable GetTransferableByThingId(int thingId)
        => transferables.Find(tr => tr.things.Any(t => t.thingIDNumber == thingId));

    public void Notify_CountChanged(Transferable tr)
    {
        // There should not really be a need to clear caches, as this dialog does not really have any.
    }

    public bool CanExistWith(Session other) => other is not MapPortalSession portalSession || portalSession.portal != portal;
}
