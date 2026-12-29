using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions
{
    internal class Page_ConfigureStartingPawns_Multifaction : Page_ConfigureStartingPawns
    {
        Faction _temporaryFactionForPawnCreation;
        Scenario _scenario;
        public bool localPreviewOnly;

        public override void PreOpen()
        {
            base.PreOpen();

            _scenario = Find.Scenario;

            GenerateTemporaryFaction();
            GeneratePawnsForConfigurePage();
        }

        public override void PostClose()
        {
            base.PostClose();

            CleanUpTemporaryFaction();
        }

        public override void DoNext()
        {
            CleanUpTemporaryFaction();

            base.DoNext();
        }

        internal void CleanUpTemporaryFaction()
        {
            if (_temporaryFactionForPawnCreation == null) return;

            if (localPreviewOnly)
            {
                // This faction and its pawns exist only in the setup UI.
                // FactionManager.Remove notifies quests, tales and live pawns;
                // none of those simulation callbacks belong to a local preview.
                foreach (var map in Find.Maps)
                {
                    map.attackTargetsCache.Notify_FactionRemoved(_temporaryFactionForPawnCreation);
                    map.pawnDestinationReservationManager.Notify_FactionRemoved(_temporaryFactionForPawnCreation);
                }
                _temporaryFactionForPawnCreation.RemoveAllRelations();
                Find.FactionManager.allFactions.Remove(_temporaryFactionForPawnCreation);
                ScribeUtil.sharedCrossRefs.Unregister(_temporaryFactionForPawnCreation);
                Find.FactionManager.RecacheFactions();
            }
            else
                Find.FactionManager.Remove(_temporaryFactionForPawnCreation);
            Find.FactionManager.toRemove.Remove(_temporaryFactionForPawnCreation);

            Current.Game.InitData.playerFaction = null;
            _temporaryFactionForPawnCreation = null;
        }

        private void GenerateTemporaryFaction()
        {
            _temporaryFactionForPawnCreation = FactionGenerator.NewGeneratedFaction(new FactionGeneratorParms(_scenario.playerFaction.factionDef));
            _temporaryFactionForPawnCreation.temporary = true;

            Find.FactionManager.Add(_temporaryFactionForPawnCreation);
        }

        private void GeneratePawnsForConfigurePage()
        {
            var prevProgramState = Current.programStateInt;
            SetEntryProgramStateForCorrectPawnCreation();

            Current.Game.InitData.playerFaction = _temporaryFactionForPawnCreation;

            try
            {
                GeneratingPawns();
            }
            finally
            {       
                Current.programStateInt = prevProgramState;
            }
        }

        private static void SetEntryProgramStateForCorrectPawnCreation()
        {
            // Set ProgramState.Entry to ensure InInterface is false.
            // (#508 Tick-git)  InInterface seems unrelated to PawnCreation to me,
            //                  but it's necessary because it makes Faction.OfPlayer return
            //                  the temporary generated faction — which is required for proper apparel generation.

            Current.programStateInt = ProgramState.Entry;
        }

        private void GeneratingPawns()
        {
            var game = Current.Game;
            var policies = game.drugPolicyDatabase.AllPolicies;
            var originalPolicies = policies.ToArray();
            var xenotypes = game.customXenotypeDatabase?.customXenotypes;
            var originalXenotypes = xenotypes?.ToArray();
            try
            {
                if (KitPawns.CurrentKit is { } kit)
                    ColonyKits.AssignIdeology(_temporaryFactionForPawnCreation, kit);
                _scenario.PostIdeoChosen();
            }
            finally
            {
                policies.Clear();
                policies.AddRange(originalPolicies);
                xenotypes?.Clear();
                xenotypes?.AddRange(originalXenotypes);
            }
        }
    }
}
