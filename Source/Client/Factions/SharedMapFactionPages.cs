using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

sealed record ColonyDraft(int mapId, FactionCreationData data, byte[] pawns, int[] relations)
{
    internal void Submit(Map map) =>
        SharedMapFactionArrival.CreateFactionOnMap(map, Multiplayer.username, data, pawns, relations);

    internal void Retry(Map map, string name, Color color)
    {
        SharedMapSetupLock.Acquire(mapId, () =>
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
    static ulong LocalSteamId => Multiplayer.session.GetPlayerInfo(Multiplayer.session.playerId)?.steamId ?? 0;

    public static void Open(Map map, string factionName, Color color, PlanetTile tile, bool fromTickZero)
    {
        string reason = Multiplayer.IsReplay || Multiplayer.Client?.State != ConnectionStateEnum.ClientPlaying || Multiplayer.session.desynced
            ? "MpVersusJoinGameBeforeFactionSetup".Translate() :
            map == null ? null : SharedMapFactionArrival.UnavailableReason(map, Multiplayer.username, LocalSteamId) ??
            SharedMapFactionArrival.UnsupportedScenarioReason(Find.Scenario);
        if (reason == null && (string.IsNullOrWhiteSpace(factionName) || factionName.Length > 40 ||
            ColonyOwnership.Instance.NameTaken(factionName, new ColonyOwner(Multiplayer.username, LocalSteamId))))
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
        var reason = map == null ? null : SharedMapFactionArrival.UnavailableReason(map, Multiplayer.username, LocalSteamId);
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
        var init = new ColonyPreview
        {
            startedFromEntry = true,
            gameToLoad = FactionCreator.preventSpecialCalculationPathInGenTicksTicksAbs
        };
        Current.Game.InitData = init;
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

        SharedMapKitPage picker = null;
        if (ColonyKits.Supported(Find.Scenario))
            init.kit = ColonyKits.All.First(k => k.Open);
        if (ColonyKits.Choosable(Find.Scenario) && !Find.IdeoManager.classicMode)
        {
            picker = new SharedMapKitPage
            {
                draw = Draw, cancel = Restore, pickedBy = ColonyOwnership.Instance.PickedBy
            };
            pages.Add(picker);
        }
        SharedMapIdeoPage ideo = null;
        if (ModsConfig.IdeologyActive && !Find.IdeoManager.classicMode)
        {
            ideo = new SharedMapIdeoPage { cancel = Restore, draw = Draw };
            pages.Add(ideo);
        }
        if (picker != null)
            picker.chosen = kit =>
            {
                init.kit = kit;
                ColonyKitPages.Link(picker, ideo, pawnPage, kit);
            };
        pages.Add(pawnPage = new SharedMapPawnPage
        {
            cancel = Restore,
            draw = Draw,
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
                        chooseIdeoInfo = init.kit is { Open: false } ? new IdeologyData() : ideo?.GetIdeologyData() ?? new IdeologyData(),
                        generateMap = map == null,
                        startingPossessions = new List<ThingDefCount>()
                    };
                    Current.programStateInt = ProgramState.Playing;
                    var session = Multiplayer.session;
                    session.retryColony = new ColonyDraft(map?.uniqueID ?? ScheduledCommand.Global, data, pawnPage.draft, pawnPage.Relations());
                    session.retryColony.Submit(map);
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

    sealed class SharedMapKitPage : Page_ColonyKit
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
                Log.Error($"Could not open colony setup: {exception}");
                Messages.Message("MpVersusColonistSetupCancelled".Translate(), MessageTypeDefOf.RejectInput, false);
            }
        }

        public override void PostClose()
        {
            base.PostClose();
            if (!navigating) cancel();
            navigating = false;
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
        public byte[] draft;
        readonly Faction[] players = Find.FactionManager.AllFactions.Where(PlayerRelations.Participating).OrderBy(f => f.loadID).ToArray();
        int[] choices;

        public int[] Relations() => players.SelectMany((p, i) => new[] { p.loadID, choices[i] }).ToArray();
        bool navigating;

        public override void DoWindowContents(Rect rect) => draw(() =>
        {
            choices ??= Enumerable.Repeat((int)FactionRelationKind.Neutral, players.Length).ToArray();
            RelationMenu.Setup(rect, players, choices);
            base.DoWindowContents(rect);
        });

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
                draft = SharedMapPawnDraft.Export(selected, (init as ColonyPreview)?.kit);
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
