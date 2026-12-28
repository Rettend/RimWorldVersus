using System.Reflection;
using System;
using System.Linq;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class MiningPriority
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "Mining_Priority.";
        var plan = new ModPatches(assembly, typeof(MiningPriority));
        ModPatches.Read Default(string field, int count = 1) =>
            plan.Filter(root + "Settings", field, count, nameof(Enabled));

        foreach (bool drill in new[] { false, true })
        {
            var giver = root + "WorkGiver_" + (drill ? "DeepDrill" : "Miner");
            plan.Add(giver + "_GetPriority_Patch", "Priority", "static Single(Single,IntRange)",
                reads: [Default(drill ? "priorityDrilling" : "priorityMining")]);
            plan.Add(giver + "_GetPriority_Patch", "Postfix", "static Void(WorkGiver_Scanner,Single&,Pawn,TargetInfo)",
                reads: [Default(drill ? "finishUpDrills" : "continueWork")]);
            plan.Add(giver + "_JobOnThing_Patch", "Prefix",
                drill ? "static Boolean(Boolean&,Pawn,Thing,Boolean)" : "static Boolean(Job&,Pawn,Thing,Boolean)",
                reads: [Default(drill ? "qualityDrilling" : "qualityMining")]);
        }
        plan.Add(root + "Prioritized_Patch", "TranspilerPostfix", "static Boolean(Boolean,WorkGiver)",
            reads: [Default("priorityMining", 2), Default("finishUpDrills"), Default("continueWork")]);
        plan.Add(root + "WorkGiver_Miner_JobOnThing_Patch", "IsGoodMiner", "static Boolean(Pawn,Type)", prefix: nameof(Best));
        return plan;
    }

    private static bool Enabled(bool value) => Multiplayer.Client != null || value;

    private static bool Best(Pawn __0, Type __1, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = true;
        if (!__0.Spawned || !PlayerRelations.Player(__0.Faction)) return false;
        float yield = __0.GetStatValue(StatDefOf.MiningYield);
        foreach (var other in __0.Map.mapPawns.PawnsInFaction(__0.Faction))
        {
            if (other == __0 || other.workSettings?.WorkIsActive(WorkTypeDefOf.Mining) != true ||
                !other.workSettings.WorkGiversInOrderNormal.Any(giver => giver.GetType() == __1) ||
                other.GetStatValue(StatDefOf.MiningYield) <= yield) continue;
            __result = false;
            JobFailReason.Is("TD.JobFailReasonNotBestMiner".Translate());
            break;
        }
        return false;
    }
}
