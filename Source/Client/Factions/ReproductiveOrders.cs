using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(HumanEmbryo), nameof(HumanEmbryo.EnsureImplantTargetValid))]
static class EmbryoOrders
{
    static bool Prefix() => Multiplayer.Client == null || !Multiplayer.InInterface;

    [MpPostfix(typeof(HumanEmbryo), nameof(HumanEmbryo.ExposeData))]
    static void Loaded(HumanEmbryo __instance)
    {
        if (Multiplayer.Client != null && Scribe.mode == LoadSaveMode.PostLoadInit)
            __instance.EnsureImplantTargetValid();
    }

    [MpPrefix(typeof(Building_GrowthVat), nameof(Building_GrowthVat.OnStop))]
    [MpPrefix(typeof(Building_GrowthVat), nameof(Building_GrowthVat.DestroyEmbryo))]
    static void Stop(Building_GrowthVat __instance, out HumanEmbryo __state) => __state = __instance.selectedEmbryo;

    [MpPostfix(typeof(Building_GrowthVat), nameof(Building_GrowthVat.OnStop))]
    [MpPostfix(typeof(Building_GrowthVat), nameof(Building_GrowthVat.DestroyEmbryo))]
    static void Stopped(Building_GrowthVat __instance, HumanEmbryo __state)
    {
        if (Multiplayer.Client != null && __state?.implantTarget == __instance && __instance.selectedEmbryo != __state)
            __state.implantTarget = null;
    }

    [MpPrefix(typeof(Building_GrowthVat), nameof(Building_GrowthVat.SelectEmbryo))]
    static bool Select(Building_GrowthVat __instance, HumanEmbryo embryo) =>
        Multiplayer.Client == null || embryo != null && embryo.implantTarget == null && __instance.selectedEmbryo == null;

    [MpTranspiler(typeof(HumanEmbryo), nameof(HumanEmbryo.GetGizmos), 1)]
    static IEnumerable<CodeInstruction> Shortcut(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var code in instructions)
        {
            if (code.StoresField(AccessTools.Field(typeof(HumanEmbryo), nameof(HumanEmbryo.implantTarget))))
            {
                yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(code);
                yield return new CodeInstruction(OpCodes.Pop);
            }
            else yield return code;
        }
    }

    [MpPostfix(typeof(Pawn), nameof(Pawn.Notify_BillDeleted))]
    static void Deleted(Pawn __instance, Bill bill)
    {
        if (Multiplayer.Client != null && bill is Bill_Medical { uniqueRequiredIngredients: { } ingredients })
            foreach (var item in ingredients)
                if (item is HumanEmbryo embryo && embryo.implantTarget == __instance) embryo.implantTarget = null;
    }

    [MpPrefix(typeof(BillStack), nameof(BillStack.Clear))]
    static void Clear(BillStack __instance)
    {
        if (Multiplayer.Client != null && __instance.billGiver is Pawn pawn)
            foreach (var bill in __instance.bills) Deleted(pawn, bill);
    }
}

[HarmonyPatch]
static class OvumOrders
{
    static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(HumanOvum), nameof(HumanOvum.GetGizmos)));

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var field = AccessTools.Field(typeof(HumanOvum), nameof(HumanOvum.fertilizingMan));
        foreach (var code in instructions)
            yield return code.StoresField(field)
                ? CodeInstruction.Call(typeof(OvumOrders), nameof(ClearInSinglePlayer)).MoveLabelsFrom(code)
                : code;
    }

    static void ClearInSinglePlayer(HumanOvum ovum, Pawn value)
    {
        if (Multiplayer.Client == null) ovum.fertilizingMan = value;
    }

    static bool Matches(Job job, HumanOvum ovum) =>
        job?.def == JobDefOf.FertilizeOvum && job.targetA.Thing == ovum;

    [MpPostfix(typeof(HumanOvum), nameof(HumanOvum.ExposeData))]
    static void Loaded(HumanOvum __instance)
    {
        if (Multiplayer.Client == null || Scribe.mode != LoadSaveMode.PostLoadInit ||
            __instance.fertilizingMan is not { } pawn || Matches(pawn.CurJob, __instance)) return;
        if (pawn.jobs?.jobQueue != null)
            foreach (var queued in pawn.jobs.jobQueue)
                if (Matches(queued.job, __instance)) return;
        __instance.fertilizingMan = null;
    }

    [MpPrefix(typeof(HumanOvum), nameof(HumanOvum.GetGizmos), 1)]
    static bool Cancel(HumanOvum __instance)
    {
        if (Multiplayer.Client == null || !Multiplayer.ExecutingCmds) return true;
        var pawn = __instance.fertilizingMan;
        if (pawn == null) return false;
        if (Matches(pawn.CurJob, __instance)) return true;
        pawn.jobs?.jobQueue.RemoveAll(pawn, job => Matches(job, __instance));
        __instance.fertilizingMan = null;
        return false;
    }

    [MpPrefix(typeof(JobDriver), nameof(JobDriver.Cleanup))]
    static void Ending(JobDriver __instance)
    {
        if (__instance is JobDriver_FertilizeOvum) Release(__instance.job, __instance.pawn);
    }

    [MpPrefix(typeof(QueuedJob), nameof(QueuedJob.Cleanup))]
    static void Cancelled(QueuedJob __instance, Pawn pawn) => Release(__instance.job, pawn);

    static void Release(Job job, Pawn pawn)
    {
        if (Multiplayer.Client != null && job?.def == JobDefOf.FertilizeOvum && job.targetA.Thing is HumanOvum ovum && ovum.fertilizingMan == pawn)
            ovum.fertilizingMan = null;
    }
}
