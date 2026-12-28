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
    private static Func<ModSettings> options;
    private static FieldInfo ignoreBusy, threshold, mining, drilling, priorityMining, priorityDrilling, partial, finish;
    private static (Pawn pawn, Type giver, int tick, bool best) last;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "Mining_Priority.";
        var plan = new ModPatches(assembly, typeof(MiningPriority));
        var type = assembly.GetType(root + "Settings", true);
        FieldInfo Field(string name, Type expected) => type.GetField(name) is { IsStatic: false } field && field.FieldType == expected
            ? field : throw new MissingFieldException(type.FullName, name);
        ignoreBusy = Field("qualityMiningIgnoreBusy", typeof(bool));
        threshold = Field("qualityGoodEnough", typeof(float));
        mining = Field("qualityMining", typeof(bool));
        drilling = Field("qualityDrilling", typeof(bool));
        priorityMining = Field("priorityMining", typeof(bool));
        priorityDrilling = Field("priorityDrilling", typeof(bool));
        partial = Field("continueWork", typeof(bool));
        finish = Field("finishUpDrills", typeof(bool));
        ModPatches.Read Read(FieldInfo field, string hook) => plan.Filter(type.FullName, field.Name, 1, hook);

        foreach (bool drill in new[] { false, true })
        {
            var giver = root + "WorkGiver_" + (drill ? "DeepDrill" : "Miner");
            plan.Add(giver + "_GetPriority_Patch", "Priority", "static Single(Single,IntRange)",
                reads: [drill ? Read(priorityDrilling, nameof(DrillPriority)) : Read(priorityMining, nameof(MinePriority))]);
            plan.Add(giver + "_GetPriority_Patch", "Postfix", "static Void(WorkGiver_Scanner,Single&,Pawn,TargetInfo)",
                reads: [drill ? Read(finish, nameof(Finish)) : Read(partial, nameof(Partial))]);
            plan.Add(giver + "_JobOnThing_Patch", "Prefix",
                drill ? "static Boolean(Boolean&,Pawn,Thing,Boolean)" : "static Boolean(Job&,Pawn,Thing,Boolean)",
                reads: [drill ? Read(drilling, nameof(Drill)) : Read(mining, nameof(Mine))]);
        }
        plan.Add(root + "Prioritized_Patch", "TranspilerPostfix", "static Boolean(Boolean,WorkGiver)",
            prefix: nameof(Prioritized));
        plan.Add(root + "WorkGiver_Miner_JobOnThing_Patch", "IsGoodMiner", "static Boolean(Pawn,Type)", prefix: nameof(Best));
        options = HostSettings.Register("mpMiningPriority", type);
        return plan;
    }

    private static bool Read(FieldInfo field, bool local) =>
        Multiplayer.Client == null ? local : (bool)field.GetValue(options());
    private static bool Mine(bool local) => Read(mining, local);
    private static bool Drill(bool local) => Read(drilling, local);
    private static bool MinePriority(bool local) => Read(priorityMining, local);
    private static bool DrillPriority(bool local) => Read(priorityDrilling, local);
    private static bool Partial(bool local) => Read(partial, local);
    private static bool Finish(bool local) => Read(finish, local);

    private static bool Prioritized(bool __0, WorkGiver __1, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = __0 || __1 is WorkGiver_Miner && (MinePriority(false) || Partial(false)) ||
            __1 is WorkGiver_DeepDrill && (DrillPriority(false) || Finish(false));
        return false;
    }

    private static bool Best(Pawn __0, Type __1, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        // One work search asks this again for every ore tile.
        int tick = Find.TickManager.TicksGame;
        if (!Multiplayer.Ticking || last.pawn != __0 || last.giver != __1 || last.tick != tick)
        {
            __result = IsBest(__0, __1);
            last = Multiplayer.Ticking ? (__0, __1, tick, __result) : default;
        }
        else __result = last.best;
        if (!__result) JobFailReason.Is("TD.JobFailReasonNotBestMiner".Translate());
        return false;
    }

    private static bool IsBest(Pawn pawn, Type type)
    {
        if (!pawn.Spawned || !PlayerRelations.Player(pawn.Faction)) return true;
        float yield = pawn.GetStatValue(StatDefOf.MiningYield);
        var settings = options();
        bool busy = (bool)ignoreBusy.GetValue(settings);
        float fraction = (float)threshold.GetValue(settings);
        foreach (var other in pawn.Map.mapPawns.PawnsInFaction(pawn.Faction))
        {
            if (other == pawn || other.workSettings?.WorkIsActive(WorkTypeDefOf.Mining) != true ||
                busy && other.CurJob?.def != JobDefOf.Mine && other.CurJob?.def != JobDefOf.OperateDeepDrill ||
                !other.workSettings.WorkGiversInOrderNormal.Any(giver => giver.GetType() == type) ||
                other.GetStatValue(StatDefOf.MiningYield) * fraction <= yield) continue;
            return false;
        }
        return true;
    }
}
