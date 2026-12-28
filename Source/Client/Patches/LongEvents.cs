using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Patches
{
    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent),
        typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action))]
    static class MarkLongEvents
    {
        private static MethodInfo MarkerMethod = AccessTools.Method(typeof(MarkLongEvents), nameof(Marker));

        static void Prefix(ref Action action, string textKey, ref bool doAsynchronously, ref Action callback)
        {
            if (Multiplayer.Client == null) return;

            bool simulation = LongEventSimulation.Capturing;
            if (Multiplayer.ExecutingCmds)
                doAsynchronously = false;

            if (simulation)
            {
                var faction = LongEventSimulation.Actor;
                action = SeedLongEvents.Wrap(LongEventSimulation.Wrap(action, faction));
                if (callback != null)
                    callback = SeedLongEvents.Wrap(LongEventSimulation.Wrap(callback, faction));
            }

            // Keep the marker on the outer delegate, after all simulation wrappers.
            if (Multiplayer.Client.State == ConnectionStateEnum.ClientPlaying && (simulation || textKey == "MpSaving"))
                action += Marker;
        }

        private static void Marker()
        {
        }

        public static bool IsTickMarked(Action action)
        {
            return action?.GetInvocationList()?.Any(d => d.Method == MarkerMethod) ?? false;
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.LongEventsUpdate))]
    static class NewLongEvent
    {
        static void Prefix(out bool __state)
        {
            __state = MarkLongEvents.IsTickMarked(LongEventHandler.currentEvent?.eventAction);
        }

        static void Postfix(bool __state)
        {
            if (Multiplayer.Client == null) return;

            // Observe the event's lifetime at the update boundary. Completion can
            // also clear the event after an exception, without running finish callbacks.
            var marked = MarkLongEvents.IsTickMarked(LongEventHandler.currentEvent?.eventAction);
            if (__state != marked)
                Multiplayer.Client.Send(new ClientFreezePacket(marked));
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.ExecuteWhenFinished))]
    static class LongEventSimulation
    {
        [ThreadStatic] internal static bool running;

        internal static bool Capturing => !Multiplayer.reloading && (Multiplayer.Ticking || Multiplayer.ExecutingCmds || running);

        internal static Faction Actor => !PlayerRelations.Active ? null :
            ConstantTicker.ticking && FactionContext.stack.Count == 0 ? Multiplayer.WorldComp.spectatorFaction : Faction.OfPlayer;

        static void Prefix(ref Action action)
        {
            // With no event or pending callback loop, vanilla runs this inline.
            if (Multiplayer.Client != null && Capturing &&
                (LongEventHandler.currentEvent != null || LongEventHandler.executingToExecuteWhenFinished))
            {
                // Visual callbacks can differ between clients. Do not advance the simulation stream.
                action = SeedLongEvents.Wrap(Wrap(action, Actor), Rand.StateCompressed.GetHashCode());
            }
        }

        internal static Action Wrap(Action action, Faction faction) => () =>
        {
            bool previous = running;
            running = true;
            try
            {
                if (action == null) return;
                if (faction == null)
                    action();
                else
                    RunAs(faction, action);
            }
            finally { running = previous; }
        };

        static void RunAs(Faction faction, Action action)
        {
            var game = Multiplayer.game;
            var local = game.RealPlayerFaction;
            var existing = game.mapComps.ToArray();
            int depth = FactionContext.stack.Count;
            try
            {
                using var managers = NativeMapIncidentState.EnterAllMapManagers(faction);
                FactionContext.Push(faction, force: true);
                action();
            }
            finally
            {
                // A join point replaces the entire game and clears its context stack.
                if (game == Multiplayer.game)
                {
                    while (FactionContext.stack.Count > depth)
                        FactionContext.Pop();

                    var changed = game.RealPlayerFaction != local;
                    if (changed)
                    {
                        FactionContext.Set(game.RealPlayerFaction);
                        game.worldComp.SetFaction(game.RealPlayerFaction);
                    }

                    // Newly generated maps were absent from the manager snapshot.
                    foreach (var comp in game.mapComps)
                        if (changed || !existing.Contains(comp))
                            comp.SetFaction(Faction.OfPlayer);
                }
            }
        }
    }

    [HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.UpdateCurrentAsynchronousEvent))]
    public static class PatchUpdateCurrentAsynchronousEventCleanUpOrder
    {
        readonly static MethodInfo OrginalMethod = AccessTools.Method(typeof(LongEventHandler), nameof(LongEventHandler.ExecuteToExecuteWhenFinished));
        readonly static MethodInfo ReplacementMethod = AccessTools.Method(typeof(PatchUpdateCurrentAsynchronousEventCleanUpOrder), nameof(ReorderCleanupCode));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(OrginalMethod))
                {
                    yield return new CodeInstruction(OpCodes.Call, ReplacementMethod);
                    yield return new CodeInstruction(OpCodes.Ret);
                }
                else
                    yield return instruction;
            }
        }

        public static void ReorderCleanupCode()
        {
            Action callback = LongEventHandler.currentEvent.callback;

            LongEventHandler.currentEvent = null;
            LongEventHandler.eventThread = null;
            LongEventHandler.levelLoadOp = null;

            LongEventHandler.ExecuteToExecuteWhenFinished();

            if (callback != null)
                callback();
        }
    }
}
