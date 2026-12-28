using RimWorld;
using UnityEngine;

namespace Multiplayer.Client.Persistent;

public class MapPortalProxy(MapPortal portal) : Dialog_EnterPortal(portal), ISwitchToMap
{
    public static MapPortalProxy drawing;
    public bool itemsReady = false;

    public int sessionId;
    public MapPortalSession Session => portal.Map?.MpComp()?.sessionManager.GetFirstWithId<MapPortalSession>(sessionId)
        is { Visible: true } session && session.portal == portal ? session : null;

    public override void DoWindowContents(Rect inRect)
    {
        drawing = this;
        var session = Session;
        SyncSessionWithTransferablesMarker.DrawnSessionWithTransferables = session;

        try
        {
            if (session == null)
            {
                Close();
                return;
            }

            if (transferables != session.transferables)
            {
                transferables = session.transferables;
                LiveTransferables.BindWidgets(transferables, pawnsTransfer, itemsTransfer);
            }
            base.DoWindowContents(inRect);
        }
        finally
        {
            drawing = null;
            SyncSessionWithTransferablesMarker.DrawnSessionWithTransferables = null;
        }
    }
}
