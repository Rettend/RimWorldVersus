using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

sealed record ColonyDraft(int mapId, FactionCreationData data, byte[] pawns)
{
    internal void Submit(Map map) =>
        SharedMapFactionArrival.CreateFactionOnMap(map, Multiplayer.username, data, pawns);

    internal void Retry(Map map, string name, Color color)
    {
        SharedMapSetupLock.Acquire(map.uniqueID, () =>
        {
            try
            {
                data.factionName = name;
                data.factionColor = color;
                Submit(map);
            }
            finally { SharedMapSetupLock.Release(); }
        });
    }
}

static class SharedMapFactionPages
{
    public static void Open(Map map, string factionName, Color color, PlanetTile tile, bool fromTickZero)
    {
        string reason = Multiplayer.IsReplay || Multiplayer.Client?.State != ConnectionStateEnum.ClientPlaying || Multiplayer.session.desynced
            ? "MpVersusJoinGameBeforeFactionSetup".Translate() :
            map == null ? null : SharedMapFactionArrival.UnavailableReason(map, Multiplayer.username) ??
            SharedMapFactionArrival.UnsupportedScenarioReason(Find.Scenario);
        if (reason == null && (string.IsNullOrWhiteSpace(factionName) || factionName.Length > 40 ||
            Find.FactionManager.AllFactions.Any(f => f.Name == factionName)))
            reason = "MpVersusFactionNameRequirement".Translate();
        if (reason != null)
        {
            Messages.Message(reason, MessageTypeDefOf.RejectInput, false);
            return;
        }

        SharedMapSetupLock.Acquire(map?.uniqueID ?? ScheduledCommand.Global, () => OpenLocked(map, factionName, color, tile, fromTickZero));
    }

    static void OpenLocked(Map map, string factionName, Color color, PlanetTile tile, bool fromTickZero)
    {
        var reason = map == null ? null : SharedMapFactionArrival.UnavailableReason(map, Multiplayer.username);
        if (reason != null)
        {
            SharedMapSetupLock.Release();
            Messages.Message(reason, MessageTypeDefOf.RejectInput, false);
            return;
        }
        var previousInit = Current.Game.InitData;
        var ideoManager = Find.IdeoManager;
        var existingIdeos = new HashSet<Ideo>(ideoManager.IdeosListForReading);
        var connection = Multiplayer.Client;
        bool restored = false;
        bool restorePending = false;
        int drawDepth = 0;
        var init = Current.Game.InitData = new GameInitData
        {
            startedFromEntry = true,
            gameToLoad = FactionCreator.preventSpecialCalculationPathInGenTicksTicksAbs
        };
        SharedMapPawnPage pawnPage = null;
        var pages = new List<Page>();
        void Restore()
        {
            if (restored)
                return;
            // Vanilla continues drawing after its Back/Start callbacks. Keep
            // InitData and the setup hold until that entire draw has unwound.
            if (drawDepth != 0)
            {
                restorePending = true;
                return;
            }
            restorePending = false;
            restored = true;
            try
            {
                if (Multiplayer.Client == connection)
                    pawnPage?.CleanUpTemporaryFaction();
                if (Current.Game?.InitData == init)
                    Current.Game.InitData = previousInit;
                if (Multiplayer.Client == connection)
                {
                    foreach (var ideo in ideoManager.IdeosListForReading.Where(i => i.id < 0 && !existingIdeos.Contains(i)).ToList())
                    {
                        ideoManager.IdeosListForReading.Remove(ideo);
                        ideoManager.toRemove.Remove(ideo);
                    }
                    Multiplayer.game.ChangeRealPlayerFaction(Multiplayer.RealPlayerFaction, regenMapDrawers: false);
                }
            }
            catch
            {
                SharedMapSetupLock.MarkUnsafeState();
                throw;
            }
            finally
            {
                try
                {
                    foreach (var page in pages.Where(p => Find.WindowStack.Windows.Contains(p)).ToList())
                        page.Close();
                }
                catch
                {
                    SharedMapSetupLock.MarkUnsafeState();
                    throw;
                }
                finally { SharedMapSetupLock.Release(); }
            }
        }
        void Draw(Action action)
        {
            if (restored)
                return;
            drawDepth++;
            try { action(); }
            finally
            {
                drawDepth--;
                if (drawDepth == 0 && restorePending)
                    Restore();
            }
        }
        SharedMapSetupLock.cleanup = Restore;

        SharedMapIdeoPage ideo = null;
        if (ModsConfig.IdeologyActive && !Find.IdeoManager.classicMode)
        {
            ideo = new SharedMapIdeoPage { cancel = Restore, draw = Draw };
            pages.Add(ideo);
        }
        pages.Add(pawnPage = new SharedMapPawnPage
        {
            cancel = Restore,
            draw = Draw,
            shared = map != null,
            localPreviewOnly = true,
            nextAct = () =>
            {
                var previousState = Current.programStateInt;
                try
                {
                    var data = new FactionCreationData
                    {
                        factionName = factionName,
                        factionColor = color,
                        startingTile = tile,
                        setupNextMapFromTickZero = fromTickZero,
                        chooseIdeoInfo = ideo?.GetIdeologyData() ?? new IdeologyData(),
                        generateMap = map == null,
                        startingPossessions = new List<ThingDefCount>()
                    };
                    Current.programStateInt = ProgramState.Playing;
                    var session = Multiplayer.session;
                    if (map != null)
                    {
                        session.retryColony = new ColonyDraft(map.uniqueID, data, pawnPage.draft);
                        session.retryColony.Submit(map);
                    }
                    else
                    {
                        foreach (var pawn in init.startingAndOptionalPawns.Take(init.startingPawnCount))
                            FactionCreator.SendPawn(session.playerId, pawn);
                        FactionCreator.CreateFaction(session.playerId, data);
                    }
                }
                catch (Exception exception)
                {
                    Log.Error($"Could not submit shared-map faction: {exception}");
                    Messages.Message("MpVersusFactionSetupSubmitFailed".Translate(), MessageTypeDefOf.RejectInput, false);
                }
                finally
                {
                    Current.programStateInt = previousState;
                    Restore();
                }
            }
        });
        try { Find.WindowStack.Add(PageUtility.StitchedPages(pages)); }
        catch
        {
            Restore();
            throw;
        }
    }

    sealed class SharedMapIdeoPage : Page_ChooseIdeo_Multifaction
    {
        public Action cancel;
        public Action<Action> draw;
        bool navigating;

        public override void DoWindowContents(Rect rect) => draw(() => base.DoWindowContents(rect));

        public override void DoNext()
        {
            navigating = true;
            try { base.DoNext(); }
            catch (Exception exception)
            {
                cancel();
                Close();
                Log.Error($"Could not open shared-map pawn setup: {exception}");
                Messages.Message("MpVersusColonistSetupCancelled".Translate(), MessageTypeDefOf.RejectInput, false);
            }
        }

        public override void DoBack()
        {
            navigating = true;
            base.DoBack();
            if (prev == null)
                cancel();
        }

        public override void PostClose()
        {
            base.PostClose();
            if (!navigating)
                cancel();
            navigating = false;
        }
    }

    sealed class SharedMapPawnPage : Page_ConfigureStartingPawns_Multifaction
    {
        public Action cancel;
        public Action<Action> draw;
        public bool shared;
        public byte[] draft;
        bool navigating;

        public override void DoWindowContents(Rect rect) => draw(() => base.DoWindowContents(rect));

        public override void DoBack()
        {
            navigating = true;
            base.DoBack();
            if (prev == null)
                cancel();
        }

        public override void DoNext()
        {
            // Snapshot before the native DoNext removes the temporary faction
            // and updates its pawns' dynamic components and needs.
            try
            {
                var init = Current.Game.InitData;
                var selected = init.startingAndOptionalPawns.Take(init.startingPawnCount).ToList();
                if (shared)
                    draft = SharedMapPawnDraft.Export(selected);
            }
            catch (Exception exception)
            {
                Log.Error($"Could not snapshot shared-map starting pawns: {exception}");
                Messages.Message("MpVersusStartingColonistsPrepareFailed".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }
            navigating = true;
            base.DoNext();
        }

        public override void PostClose()
        {
            base.PostClose();
            if (!navigating)
                cancel();
            navigating = false;
        }
    }
}
