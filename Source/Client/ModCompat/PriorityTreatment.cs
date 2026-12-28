using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PriorityTreatment
{
    private static Func<ModSettings> options;
    private static FieldInfo patients;
    private static MethodInfo scan;
    private static Func<bool> anyPatients;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "TKS_PriorityTreatment.";
        const string component = root + "MapComponent_PriorityTreatment";
        const string mod = root + "TKS_PriorityTreatment";
        var plan = new ModPatches(assembly, typeof(PriorityTreatment));
        var settings = assembly.GetType(mod + "Settings", true);
        options = PawnSettings.Register("mpPriorityCare", settings, mod);
        void Pin(List<CodeInstruction> il) => PawnSettings.Redirect(il, settings, typeof(PriorityTreatment), nameof(Host));
        patients = AccessTools.Field(assembly.GetType(component, true), "tendablePawns")
            ?? throw new MissingFieldException("tendablePawns");
        scan = plan.Method(component, "SomeoneNeedsTreatment", "List`1()");
        plan.Add(component, "SomeoneNeedsTreatment", "List`1()", change: Pin);
        plan.Add(component, "FinalizeInit", "Void()", nameof(SinglePlayer));
        plan.Add(component, "MapComponentTick", "Void()", nameof(SinglePlayer));
        anyPatients = (Func<bool>)plan.Method(mod, "get_AnyPatientsListed", "static Boolean()").CreateDelegate(typeof(Func<bool>));
        void Gate(List<CodeInstruction> il) => ModPatches.Replace(il, OpCodes.Call, mod + ".get_AnyPatientsListed",
            1, AccessTools.Method(typeof(PriorityTreatment), nameof(Available)));
        plan.Add(root + "Pawn_JobTracker_Patches", "TryFindAndStartJob_prefix",
            "static Boolean(Pawn_JobTracker&,Pawn)", change: Gate);
        plan.Add(mod, "MakePriorityTreatmentJob", "static Job(Pawn,Pawn&,Job&,String)", nameof(Refresh),
            finalizer: nameof(Restore), change: Pin);
        plan.Add(mod, "TooFarToCarry", "static Boolean(Pawn,Pawn,Building_Bed)", change: Pin);
        plan.Add(root + "Pawn_Patches", "TickRare_Prefix", "static Boolean(Pawn&)", change: il => { Gate(il); Pin(il); });
        plan.Add(root + "Bill_Medical_Patches", "PawnAllowedToStartAnew_postfix",
            "static Void(Bill_Medical,Pawn,Boolean&)", change: Pin);
        return plan;
    }

    private static ModSettings Host(ModSettings local) => SinglePlayer() ? local : options();

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static bool Available() => SinglePlayer() ? anyPatients() : !Multiplayer.InInterface;

    // Rebuild on demand so neither the last faction scanned nor a reload changes the next job.
    private static bool Refresh(Pawn __0, out Map __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        if (__0.Map is not { } map || !PlayerRelations.Player(__0.Faction) || __0.IsPrisoner) return false;
        map.PushFaction(__0.Faction, force: true);
        __state = map;
        var component = map.GetComponent(patients.DeclaringType);
        var list = (List<Pawn>)scan.Invoke(component, null);
        patients.SetValue(component, list.Where(p => (p.HostFaction ?? p.Faction) == __0.Faction)
            .OrderBy(p => HealthUtility.TicksUntilDeathDueToBloodLoss(p)).ThenBy(p => p.thingIDNumber).ToList());
        return true;
    }

    private static void Restore(Map __state) => __state?.PopFaction();
}
