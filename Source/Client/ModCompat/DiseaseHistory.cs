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

internal static class DiseaseHistory
{
    private static MethodInfo lookup;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string tracker = "DiseaseImmunityProgressTracker.Core.DiseaseTracker";
        var plan = new ModPatches(assembly, typeof(DiseaseHistory));
        lookup = plan.Method(tracker, "GetHistory", "DiseaseHistory(Hediff)");
        plan.Add(tracker, "GetOrCreateHistory", "DiseaseHistory(Hediff)", nameof(Read));
        plan.Add("DiseaseImmunityProgressTracker.Core.PrognosisCalculator", "Calculate",
            "static PrognosisResult(Hediff,DiseaseHistory)", change: il =>
                ModPatches.Replace(il, OpCodes.Callvirt, "Verse.ImmunityHandler.TryAddImmunityRecord", 1,
                    AccessTools.Method(typeof(DiseaseHistory), nameof(EnsureRecord))));
        plan.Add(tracker, "ExposeData", "Void()", postfix: nameof(SaveTick));
        plan.Add(tracker, "UpdateAllDiseases", "Void(Int32)", change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "Verse.Pawn.get_IsColonist", 1,
                AccessTools.Method(typeof(DiseaseHistory), nameof(Track))));
        plan.Add("DiseaseImmunityProgressTracker.Patches.TendingContext", "Begin",
            "static Void(Pawn,Medicine)", postfix: nameof(Names));
        return plan;
    }

    private static void EnsureRecord(ImmunityHandler handler, HediffDef def, HediffDef source)
    {
        if (!Multiplayer.InInterface) handler.TryAddImmunityRecord(def, source);
    }

    private static bool Track(Pawn pawn) => Multiplayer.Client == null ? pawn.IsColonist :
        Patches.RecacheColonistBelieverCountPatch.IsColonistAnyFaction(pawn) ||
        pawn.IsPrisoner && PlayerRelations.Player(pawn.HostFaction) ||
        pawn.RaceProps.Animal && PlayerRelations.Player(pawn.Faction);

    private static void SaveTick(ref int ___lastUpdateTick)
    {
        if (Multiplayer.Client != null) Scribe_Values.Look(ref ___lastUpdateTick, "versusLastDiseaseUpdate");
    }

    private static bool Read(object __instance, Hediff __0, ref object __result)
    {
        if (!Multiplayer.InInterface) return true;
        __result = lookup.Invoke(__instance, [__0]);
        if (__result == null && __0 != null)
            __result = Activator.CreateInstance(lookup.ReturnType, __0.loadID, Find.TickManager.TicksGame);
        return false;
    }

    private static void Names(Pawn __0, Medicine __1, ref string ___DoctorName, ref string ___MedicineName)
    {
        if (Multiplayer.Client == null) return;
        ___DoctorName = __0?.Name?.ToStringShort ?? __0?.def.defName ?? "Self/Unknown";
        ___MedicineName = __1?.def.defName ?? "No medicine";
    }
}
