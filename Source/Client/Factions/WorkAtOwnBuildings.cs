using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// Orders given by the player don't pass through this check, so an ally's bench can still be used on request.
[HarmonyPatch]
static class WorkAtOwnBuildings
{
    static MethodBase TargetMethod() =>
        MpMethodUtil.GetLocalFunc(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage), localFunc: "Validator");

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var forbidden = AccessTools.Method(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden), [typeof(Thing), typeof(Pawn)]);
        int found = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(forbidden))
            {
                instruction.operand = AccessTools.Method(typeof(WorkAtOwnBuildings), nameof(Unavailable));
                found++;
            }
            yield return instruction;
        }
        if (found != 1) throw new InvalidOperationException($"Expected one forbidden check for automatic work, found {found}.");
    }

    static bool Unavailable(Thing t, Pawn pawn) =>
        t.IsForbidden(pawn) || t is Building && PlayerRelations.Pair(t.Faction, pawn.Faction) &&
        pawn.Map.designationManager.DesignationOn(t) == null &&
        !(t is Building_WorkTable or Building_ResearchBench && PlayerRelations.Allied(pawn.Faction, t.Faction));
}
