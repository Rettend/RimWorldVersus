using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Persistent;

internal static class CancelColonySessions
{
    static IEnumerable<SessionManager> Managers()
    {
        yield return Multiplayer.WorldComp.sessionManager;
        foreach (var map in Find.Maps)
            if (map.MpComp()?.sessionManager is { } manager) yield return manager;
    }

    static (Faction owner, string label) Describe(Session session) => session switch
    {
        CaravanFormingSession forming => (forming.faction, "MpCaravanFormingSession"),
        CaravanSplittingSession split => (split.Caravan?.Faction, "MpCaravanSplittingSession"),
        TransporterLoading loading => (loading.faction, "MpTransportLoadingSession"),
        MapPortalSession portal => (portal.owner, "MpMapPortalSession"),
        RitualSession ritual => (ritual.owner, "MpRitualSession"),
        PsychicRitualSession psychic => (psychic.owner, "MpPsychicRitualSession"),
        MpTradeSession trade => (trade.NegotiatorFaction, "MpTradingSession"),
        _ => default
    };

    internal static void Cancel(int factionId, bool keepOnly = false)
    {
        foreach (var manager in Managers())
            foreach (var session in manager.AllSessions.ToArray())
            {
                var (owner, label) = Describe(session);
                if (label != null && (owner?.loadID == factionId) != keepOnly)
                    Remove(manager, session);
            }
    }

    static void Remove(SessionManager manager, Session session)
    {
        if (session is CaravanFormingSession forming) forming.StopRoutePlanner();
        manager.RemoveSession(session);
    }

    internal static void CancelOne(int sessionId)
    {
        foreach (var manager in Managers())
            if (manager.GetFirstWithId(sessionId) is { } session && Describe(session).label != null)
            {
                Remove(manager, session);
                return;
            }
    }

    internal static FloatMenuOption HostOption(Session session)
    {
        var (owner, label) = Describe(session);
        if (label == null || owner == null || session is MpTradeSession { Visible: false }) return null;
        var name = session is MapPortalSession portal ? label.Translate(portal.portal.Label) : label.Translate();
        int id = session.SessionId;
        return new FloatMenuOption($"{"CancelButton".Translate()}: {owner.Name} — {name}", () => CancelOne(id));
    }
}
