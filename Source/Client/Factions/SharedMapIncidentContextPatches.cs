using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
internal static class SharedMapIncidentContextWorkerPatch
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        // These are child calls inside IncidentWorker.TryExecute, so the
        // AsyncTime MapContextIncidentExecute prefix has already established
        // the incoming storyteller's faction and map managers. This ordering
        // does not depend on equal-priority prefixes on the outer method.
        yield return AccessTools.DeclaredMethod(typeof(IncidentWorker_VisitorGroup), "TryExecuteWorker");
        yield return AccessTools.DeclaredMethod(typeof(IncidentWorker_TraderCaravanArrival), "TryExecuteWorker");
        yield return AccessTools.DeclaredMethod(typeof(IncidentWorker_RaidEnemy), "TryExecuteWorker");
    }

    internal static void Prefix(IncidentWorker __instance, IncidentParms parms, out SharedMapIncidentContext.Scope __state) =>
        __state = SharedMapIncidentContext.EnterIncident(__instance, parms);

    internal static void Finalizer(SharedMapIncidentContext.Scope __state) => __state.Dispose();
}

[HarmonyPatch(typeof(LordManager), nameof(LordManager.AddLord))]
internal static class SharedMapIncidentContextCapturePatch
{
    internal static void Prefix(LordManager __instance, Lord newLord) => SharedMapIncidentContext.CaptureLord(__instance, newLord);
}

[HarmonyPatch(typeof(Lord), nameof(Lord.ExposeData))]
internal static class SharedMapIncidentContextSavePatch
{
    // Resolve before the native PostLoadInit rebuilds its graph via SetJob.
    internal static void Prefix(Lord __instance) => SharedMapIncidentContext.ExposeReceiver(__instance);
}

[HarmonyPatch]
internal static class SharedMapIncidentContextLordPatch
{
    internal static IEnumerable<MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(Lord)).Where(method =>
            method.Name.StartsWith("Notify_") || method.Name is
                "LordTick" or "CheckTransitionOnSignal" or "ReceiveMemo" or "GotoToil" or "SetJob" or "Cleanup" or
                "AddPawn" or "AddPawns" or "AddPawnInternal" or "AddBuilding" or "AddCorpse" or
                "RemovePawn" or "RemovePawns" or "RemoveAllPawns" or "RemoveAllBuildings");

    internal static void Prefix(Lord __instance, out SharedMapIncidentContext.Scope __state) =>
        __state = SharedMapIncidentContext.EnterLord(__instance);

    internal static void Finalizer(SharedMapIncidentContext.Scope __state) => __state.Dispose();
}

[HarmonyPatch]
internal static class PlayerRitualOutcome
{
    internal static IEnumerable<MethodBase> TargetMethods() =>
        typeof(LordJob_Ritual).Assembly.GetTypes()
            .Where(t => typeof(LordJob_Ritual).IsAssignableFrom(t))
            .SelectMany(t => AccessTools.GetDeclaredMethods(t))
            .Where(m => m.Name == nameof(LordJob_Ritual.ApplyOutcome) && !m.IsAbstract);

    internal static void Prefix(LordJob_Ritual __instance, out SharedMapIncidentContext.Scope __state) =>
        __state = SharedMapIncidentContext.EnterLord(__instance.lord);

    internal static void Finalizer(SharedMapIncidentContext.Scope __state) => __state.Dispose();
}

[HarmonyPatch]
internal static class SharedMapIncidentContextPawnPatch
{
    // TickInterval executes job drivers and think trees in 1.6. Tick handles
    // per-tick actions, and TickRare covers the native rare-tick pawn path.
    internal static IEnumerable<MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(Pawn)).Where(method =>
            method.Name is "Tick" or "TickInterval" or "TickRare");

    // Inside ThingMethodPatches' NPC-faction push (which intentionally does not
    // change OfPlayer), with cleanup before that existing patch pops its stack.
    [HarmonyPriority(MpPriority.MpFirst - 1)]
    internal static void Prefix(Pawn __instance, out SharedMapIncidentContext.Scope __state) =>
        __state = SharedMapIncidentContext.EnterPawn(__instance);

    internal static void Finalizer(SharedMapIncidentContext.Scope __state) => __state.Dispose();
}

[HarmonyPatch]
internal static class SharedMapIncidentContextJobPatch
{
    // Also cover jobs issued/replaced outside a pawn tick, including signal
    // transitions and native queued jobs. Do not change hostility/target caches.
    internal static IEnumerable<MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(Pawn_JobTracker)).Where(method => method.Name is
            "StartJob" or "EndCurrentJob" or "CheckForJobOverride" or "JobTrackerTick" or "JobTrackerTickInterval" or
            "DetermineNextJob" or "DetermineNextConstantThinkTreeJob");

    [HarmonyPriority(Priority.Low)]
    internal static void Prefix(Pawn_JobTracker __instance, out SharedMapIncidentContext.Scope __state) =>
        __state = SharedMapIncidentContext.EnterPawn(__instance.pawn);

    // The existing Start/End/Override finalizers run at normal priority and must
    // pop after this inner receiving context, not before it.
    [HarmonyPriority(Priority.High)]
    internal static void Finalizer(SharedMapIncidentContext.Scope __state) => __state.Dispose();
}
