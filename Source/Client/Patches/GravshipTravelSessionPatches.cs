using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Util;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace Multiplayer.Client.Patches
{
    #region Input

    [HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.PreLaunchConfirmation))]
    public static class PatchGravshipPreLaunchConfirmation
    {
        static void Prefix(Building_GravEngine engine, ref Action launchAction)
        {
            if (Multiplayer.Client == null) return;

            GravshipTravelUtils.OpenSessionAt(engine.Map.Tile);
        }
    }

    [HarmonyPatch]
    public static class PatchGravshipPreLaunchCancel
    {
        static MethodBase TargetMethod()
        {
            return MpMethodUtil.GetLambda(typeof(GravshipUtility), nameof(GravshipUtility.PreLaunchConfirmation), lambdaOrdinal: 4);
        }

        static void Postfix()
        {
            if (Multiplayer.Client == null) return;
            if (!Multiplayer.ExecutingCmds) return;

            GravshipTravelUtils.CloseSessionAt(Find.CurrentMap.Tile);
            GravshipTravelUtils.CloseGravshipPrelaunchDialog();
        }
    }

    [HarmonyPatch(typeof(CompPilotConsole), nameof(CompPilotConsole.StartChoosingDestination_NewTemp))]
    public static class PatchPilotConsoleStartChoosingDestination
    {
        static void Postfix(CompPilotConsole __instance, bool launching)
        {
            if (Multiplayer.Client == null) return;
            if (!launching) return;

            GravshipTravelUtils.CloseGravshipPrelaunchDialog();
            GravshipTravelUtils.OpenSessionAt(__instance.engine.Map.Tile);
        }
    }

    [HarmonyPatch]
    static class PatchTilePickerCancelLambda
    {
        static MethodBase TargetMethod()
        {
            return MpMethodUtil.GetLambda(typeof(CompPilotConsole), nameof(CompPilotConsole.StartChoosingDestination_NewTemp), lambdaOrdinal: 4);
        }

        static void Prefix(bool ___launching, ref bool __state)
        {
            if (Multiplayer.Client == null || ___launching || Multiplayer.dontSync)
                return;

            Multiplayer.dontSync = true;
            __state = true;
        }

        // TODO: Something in Feedback.cs seems to block the wantedMode switch.
        // For now, it's set manually - consider keeping it this way permanently.
        static void Finalizer(bool ___launching, PlanetTile ___curTile, bool __state)
        {
            if (Multiplayer.Client == null) return;
            if (__state) Multiplayer.dontSync = false;
            if (!Multiplayer.ExecutingCmds || !___launching) return;

            Find.World.renderer.wantedMode = WorldRenderMode.None;
            Find.TilePicker.StopTargetingInt();
            GravshipTravelUtils.CloseSessionAt(___curTile);
        }
    }

    [HarmonyPatch]
    public static class PatchGravshipMapArriveMethods
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.ArriveExistingMap));
            yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.ArriveNewMap));
        }
        static void Postfix(Gravship gravship)
        {
            if (Multiplayer.Client == null) return;

            GravshipTravelUtils.OpenSessionAt(gravship.destinationTile);
        }
    }

    [HarmonyPatch(typeof(Designator_MoveGravship), nameof(Designator_MoveGravship.DesignateSingleCell))]
    public static class PatchGravshipDesignatorDeselectForAllClients
    {
        static void Prefix() => CancelDesignatorDeselection.EnableCanceling();

        static void Finalizer() => CancelDesignatorDeselection.DisableCanceling();
    }

    [HarmonyPatch(typeof(GravshipLandingMarker), nameof(GravshipLandingMarker.BeginLanding))]
    public static class PatchBeginLandingToSyncWithClients
    {
        static bool Prefix(GravshipLandingMarker __instance)
        {
            if (Multiplayer.Client == null) return true;
            if (Multiplayer.ExecutingCmds) return true;

            if (LandingOrders.Owned(__instance, Multiplayer.RealPlayerFaction))
                SyncBeginLanding(__instance, __instance.Position, __instance.GravshipRotation);

            return false;
        }

        [SyncMethod]
        public static void SyncBeginLanding(GravshipLandingMarker landingMarker, IntVec3 position, Rot4 rotation)
        {
            var gravshipController = Find.GravshipController;
            if (!LandingOrders.Owned(landingMarker, TickPatch.currentExecutingCmdFaction) ||
                landingMarker != gravshipController.landingMarker || !landingMarker.Spawned ||
                landingMarker.Position != position || landingMarker.GravshipRotation != rotation) return;

            landingMarker.BeginLanding(gravshipController);
            gravshipController.landingMarker = null;

            if (!TickPatch.currentExecutingCmdIssuedBySelf)
                SoundDefOf.Gravship_Land.PlayOneShotOnCamera();
        }
    }

    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.AbortLanding))]
    public static class PatchAbortLandingToCloseSession
    {
        static bool Prefix(WorldComponent_GravshipController __instance, out GravshipLandingMarker __state)
        {
            __state = __instance.landingMarker;
            return Multiplayer.Client == null || !Multiplayer.ExecutingCmds ||
                __instance.landingMap != null && LandingOrders.Owned(__state, TickPatch.currentExecutingCmdFaction);
        }

        static void Postfix(WorldComponent_GravshipController __instance, GravshipLandingMarker __state)
        {
            if (Multiplayer.Client != null && Multiplayer.ExecutingCmds && __state != null && __instance.landingMarker == null)
                GravshipTravelUtils.CloseSessionAt(__instance.landingTile);
        }
    }

    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.PlaceGravship))]
    public static class PatchPlaceGravshipToUpdateSystemsAfterTheySpawn
    {
        static void Postfix(Map map)
        {
            if (Multiplayer.Client == null) return;

            map.glowGrid.GlowGridUpdate_First();
        }
    }

    #endregion

    #region Landing/Takeoff freeze

    [HarmonyPatch]
    public static class PatchGravshipCutsceneToFreeze
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff));
            yield return AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateLanding));
        }

        static void Postfix(bool __runOriginal)
        {
            if (Multiplayer.Client == null || !__runOriginal) return;

            GravshipTravelUtils.StartFreeze();
        }
    }

    // Cutscenes end in a frame update, but abandoning the map and landing mishaps are part of the simulation.
    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentUpdate))]
    static class GravshipCutsceneEndSimulation
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> insts)
        {
            var takeoff = AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.TakeoffEnded));
            var landing = AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.LandingEnded));
            int replaced = 0;
            foreach (var inst in insts)
            {
                if (inst.Calls(takeoff) || inst.Calls(landing))
                {
                    inst.operand = AccessTools.Method(typeof(GravshipCutsceneEndSimulation), inst.Calls(takeoff) ? nameof(EndTakeoff) : nameof(EndLanding));
                    inst.opcode = OpCodes.Call;
                    replaced++;
                }
                yield return inst;
            }
            if (replaced != 2)
                throw new InvalidOperationException($"Expected two gravship cutscene endings, found {replaced}.");
        }

        static void EndTakeoff(WorldComponent_GravshipController controller) => Run(controller, controller.TakeoffEnded);
        static void EndLanding(WorldComponent_GravshipController controller) => Run(controller, controller.LandingEnded);

        static void Run(WorldComponent_GravshipController controller, Action end)
        {
            if (Multiplayer.Client == null)
            {
                end();
                return;
            }

            var engine = controller.gravship.Engine;
            var ticks = Find.TickManager;
            var (game, start) = (ticks.ticksGameInt, ticks.gameStartAbsTick);
            if (controller.map?.AsyncTime() is { } time)
                (ticks.ticksGameInt, ticks.gameStartAbsTick) = (time.mapTicks, time.GameStartAbsTick);
            try
            {
                SeedLongEvents.Wrap(LongEventSimulation.Wrap(end, PlayerRelations.Active ? engine.Faction : null), Seed(engine))();
            }
            finally
            {
                (ticks.ticksGameInt, ticks.gameStartAbsTick) = (game, start);
            }
        }

        internal static int Seed(Building_GravEngine engine) =>
            Gen.HashCombineInt(engine.thingIDNumber, Multiplayer.AsyncWorldTime.worldTicks);
    }

    [HarmonyPatch]
    static class SeedGravshipMove
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.RemoveGravshipFromMap));
            yield return AccessTools.Method(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.PlaceGravship));
        }

        static void Prefix(object __0, ref bool __state)
        {
            var engine = __0 as Building_GravEngine ?? (__0 as Gravship)?.Engine;
            if (Multiplayer.Client == null || engine == null) return;
            Rand.PushState(GravshipCutsceneEndSimulation.Seed(engine));
            __state = true;
        }

        static void Finalizer(bool __state)
        {
            if (__state) Rand.PopState();
        }
    }

    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.TakeoffEnded))]
    public static class PatchGravshipTakeoffEnded
    {
        static void Prefix(WorldComponent_GravshipController __instance)
        {
            if (Multiplayer.Client == null) return;

            GravshipTravelUtils.StopFreeze();
            GravshipTravelUtils.CloseSessionAt(__instance.takeoffTile);
        }
    }

    // TODO: Is the random pushing here necessary? This might be related to issue #638.
    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.LandingEnded))]
    public static class PatchGravshipLandingEnded
    {
        static void Prefix(WorldComponent_GravshipController __instance, ref bool __state)
        {
            if (Multiplayer.Client == null) return;

            if (__instance.map?.AsyncTime() is { } time)
            {
                Rand.PushState();
                __state = true;
                Rand.StateCompressed = time.randState;
                time.DesiredTimeSpeed = TimeSpeed.Normal;
            }

            GravshipTravelUtils.StopFreeze();
            GravshipTravelUtils.CloseSessionAt(__instance.gravship.destinationTile);
        }

        static void Finalizer(bool __state)
        {
            if (__state) Rand.PopState();
        }
    }
    #endregion

    // TODO: Check what this actually does and whether it’s still necessary
    // Stop the landing co message from showing every game tick
    [HarmonyPatch(typeof(TickManager), nameof(TickManager.PlayerCanControl), MethodType.Getter)]
    public static class PatchTickmanagerPlayerCanControlGetter
    {
        private static bool shownLandingMessage = false;

        static bool Prefix(ref AcceptanceReport __result)
        {
            if (Multiplayer.Client == null) return true;

            WorldComponent_GravshipController gravshipController = Find.GravshipController;
            if (gravshipController != null && gravshipController.LandingAreaConfirmationInProgress)
            {
                __result = shownLandingMessage ? false : "MessageConfirmLandingAreaFirst".Translate();
                shownLandingMessage = true;
                return false;
            }

            // Not in a landing session, use vanilla logic for player control
            __result = Current.Game.PlayerHasControl;
            return false;
        }

        // Call this when the landing session ends (e.g., in your session cleanup)
        public static void ResetLandingMessageFlag() => shownLandingMessage = false;
    }
}
