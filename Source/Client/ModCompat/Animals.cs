using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class Animals
{
    private static MethodInfo originalAnimals;
    private static FieldInfo id, path, startOwner, endOwner, startAnimal, failureOwner;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "AnimalsAreFunContinued.";
        const string cache = root + "Data.AnimalCache";
        const string driver = root + "JobDrivers.JobBase";
        const string start = driver + "+<>c__DisplayClass3_0";
        const string end = driver + "+<>c__DisplayClass4_0";
        const string actions = root + "Toils.PawnActions";
        const string failure = actions + "+<>c__DisplayClass6_0";
        var plan = new ModPatches(assembly, typeof(Animals));
        id = Field(driver, "InteractiveTargetCurrentJobId", "System.Nullable`1[System.Int32]");
        path = Field(root + "JobDrivers.PathableJobBase", "Path", "System.Collections.Generic.List`1[Verse.LocalTargetInfo]");
        startOwner = Field(start, "<>4__this", driver);
        startAnimal = Field(start, "target", "Verse.Pawn");
        endOwner = Field(end, "<>4__this", driver);
        failureOwner = Field(failure, "jobDriver", driver);
        originalAnimals = plan.Method(cache, "GetAvailableAnimals", "static IEnumerable`1(Map)");
        plan.Add(cache, "GetAvailableAnimal", "static Pawn(Pawn)", change: il =>
        {
            ModPatches.Replace(il, OpCodes.Callvirt, "System.Random.Next", 1,
                AccessTools.Method(typeof(Animals), nameof(Roll)), addPawn: true);
            ModPatches.Replace(il, OpCodes.Call, cache + ".GetAvailableAnimals", 2,
                AccessTools.Method(typeof(Animals), nameof(Candidates)), addPawn: true);
        });
        plan.Add(start, "<StartJobForTarget>b__0", "Void()", prefix: nameof(Start));
        plan.Add(failure, "<HasToilFailed>b__0", "Boolean()", prefix: nameof(Failed));
        plan.Add(driver, "StopJobForTarget", "Void()", prefix: nameof(Current));
        plan.Add(driver, "InteractiveTargetHasJob", "Boolean()", prefix: nameof(Current));
        plan.Add(end, "<EndJobForTarget>b__0", "Void()", prefix: nameof(End));
        plan.Add(actions, "EndAnimalJobOnFail", "static Void(Pawn,Nullable`1)", prefix: nameof(EndOnFailure));
        plan.Native(typeof(JobDriver), nameof(JobDriver.ExposeData), postfix: nameof(Expose));
        return plan;

        FieldInfo Field(string type, string name, string expected)
        {
            var field = assembly.GetType(type, true).GetField(name);
            if (field?.FieldType.ToString() != expected) throw new MissingFieldException(type, name);
            return field;
        }
    }

    private static int Roll(Random random, int min, int max, Pawn pawn) =>
        Multiplayer.Client == null ? random.Next(min, max) :
            Rand.RangeSeeded(min, max, Gen.HashCombineInt(pawn.thingIDNumber, Find.TickManager.TicksGame));

    private static IEnumerable<Thing> Candidates(Map map, Pawn pawn)
    {
        if (Multiplayer.Client == null) return (IEnumerable<Thing>)originalAnimals.Invoke(null, [map]);
        if (map == null || pawn.Faction == null) return Array.Empty<Thing>();
        return map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == pawn.Faction && p.RaceProps.Animal)
            .OrderBy(p => p.thingIDNumber);
    }

    private static Pawn Pet(JobDriver driver) => driver.job?.targetB.Pawn;

    private static bool Valid(JobDriver driver) =>
        Pet(driver) is { Spawned: true, jobs: not null } pet && driver.pawn?.Faction != null &&
        pet.Faction == driver.pawn.Faction && pet.Map == driver.pawn.Map;

    private static bool Start(object __instance)
    {
        if (Multiplayer.Client == null) return true;
        var driver = (JobDriver)startOwner.GetValue(__instance);
        if (Valid(driver) && Pet(driver) == startAnimal.GetValue(__instance)) return true;
        driver.EndJobWith(JobCondition.Incompletable);
        return false;
    }

    private static bool Failed(object __instance, ref bool __result)
    {
        if (Multiplayer.Client == null || Valid((JobDriver)failureOwner.GetValue(__instance))) return true;
        __result = true;
        return false;
    }

    private static bool Current(JobDriver __instance)
    {
        if (Multiplayer.Client == null) return true;
        if (Valid(__instance) && id.GetValue(__instance) is int saved && Pet(__instance).CurJob?.loadID == saved)
            return true;
        id.SetValue(__instance, null);
        return false;
    }

    private static bool End(object __instance) =>
        Multiplayer.Client == null || Current((JobDriver)endOwner.GetValue(__instance));

    private static bool EndOnFailure(Pawn __0, int? __1) =>
        Multiplayer.Client == null || __1.HasValue && __0?.Spawned == true && __0.jobs?.curJob?.loadID == __1;

    private static void Expose(JobDriver __instance)
    {
        if (Multiplayer.Client == null || !id.DeclaringType.IsInstanceOfType(__instance)) return;
        int saved = (int?)id.GetValue(__instance) ?? -1;
        Scribe_Values.Look(ref saved, "mpPetJobId", -1);
        if (Scribe.mode == LoadSaveMode.LoadingVars)
            id.SetValue(__instance, saved == -1 ? null : saved);
        if (Scribe.mode == LoadSaveMode.PostLoadInit && path.DeclaringType.IsInstanceOfType(__instance))
            path.SetValue(__instance, __instance.job.targetQueueA);
    }
}