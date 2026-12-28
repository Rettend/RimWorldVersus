using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.QuestGen;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(QuestScriptDef), nameof(QuestScriptDef.CanRun), [typeof(Slate), typeof(IIncidentTarget)])]
static class ColonyQuestCache
{
    internal sealed class Cache
    {
        internal int tick = int.MinValue;
        internal int points;
        internal bool result;
    }

    sealed class Factions
    {
        internal readonly ConditionalWeakTable<Faction, Cache> byFaction = new();
        internal readonly Cache unowned = new();
    }

    sealed class Targets
    {
        internal readonly ConditionalWeakTable<IIncidentTarget, Factions> byTarget = new();
        internal readonly Factions none = new();
    }

    static readonly ConditionalWeakTable<MultiplayerGame, ConditionalWeakTable<QuestScriptDef, Targets>> games = new();

    internal static Cache For(MultiplayerGame game, QuestScriptDef def, IIncidentTarget target, Faction faction)
    {
        var targets = games.GetOrCreateValue(game).GetOrCreateValue(def);
        var factions = target == null ? targets.none : targets.byTarget.GetOrCreateValue(target);
        return faction == null ? factions.unowned : factions.byFaction.GetOrCreateValue(faction);
    }

    internal struct State
    {
        internal Cache cache;
        internal int tick;
        internal int points;
        internal bool result;
        internal bool ui;
    }

    static void Prefix(QuestScriptDef __instance, IIncidentTarget target, ref State __state)
    {
        if (!PlayerRelations.Active) return;
        __state.tick = __instance.lastCheckCanRunTick;
        __state.points = __instance.lastCheckCanRunPoints;
        __state.result = __instance.lastCanRunResult;
        __state.ui = Multiplayer.InInterface;
        if (__state.ui) Rand.PushState();
        else __state.cache = For(Multiplayer.game, __instance, target, Faction.OfPlayerSilentFail);
        __instance.lastCheckCanRunTick = __state.cache?.tick ?? int.MinValue;
        __instance.lastCheckCanRunPoints = __state.cache?.points ?? 0;
        __instance.lastCanRunResult = __state.cache?.result ?? false;
    }

    static void Finalizer(QuestScriptDef __instance, State __state)
    {
        if (__state.cache is { } cache)
        {
            cache.tick = __instance.lastCheckCanRunTick;
            cache.points = __instance.lastCheckCanRunPoints;
            cache.result = __instance.lastCanRunResult;
        }
        else if (__state.ui) Rand.PopState();
        else return;

        __instance.lastCheckCanRunTick = __state.tick;
        __instance.lastCheckCanRunPoints = __state.points;
        __instance.lastCanRunResult = __state.result;
    }
}
