using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class Keyz
{
    private static FieldInfo hadDesignation;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(Keyz));
        const string root = "KeyzAllowUtilities.";
        var driver = assembly.GetType(root + "JobDriver_FinishOff", true);
        hadDesignation = driver.GetField("_hadDesignationAtStart", BindingFlags.NonPublic | BindingFlags.Instance);
        if (hadDesignation?.FieldType.FullName != typeof(bool).FullName)
            throw new MissingFieldException(driver.FullName, "_hadDesignationAtStart");
        plan.Native(typeof(JobDriver), nameof(JobDriver.ExposeData), postfix: nameof(Expose));
        plan.Add(root + "Designator_FinishOff", "DesignateThing", "Void(Thing)", change: il =>
            ModPatches.Replace(il, OpCodes.Call, "UnityEngine.Event.get_current", 1,
                AccessTools.Method(typeof(Keyz), nameof(DesignationEvent))));

        // The previous release predates Party Hunt. Keyz's MP assembly only syncs hauling.
        if (assembly.ManifestModule.ModuleVersionId == new Guid("1226b6f3-d401-4d84-9e81-d959ec974706")) return plan;
        plan.Add(root + "PartyHunt", "SetEnabled", "static Void(Pawn,Boolean)", prefix: nameof(Owned));
        plan.sync = plan.targets[^1].method;
        return plan;
    }

    // Designation commands carry no Shift state. The explicit strip-and-finish order carries its own job def.
    private static Event DesignationEvent() => Multiplayer.Client == null ? Event.current : null;

    private static bool Owned(Pawn __0)
    {
        if (Multiplayer.Client == null) return true;
        var actor = Multiplayer.InInterface ? Faction.OfPlayer : TickPatch.currentExecutingCmdFaction;
        return PlayerRelations.Player(actor) && __0 is { Spawned: true, Dead: false } && __0.Faction == actor;
    }

    private static void Expose(JobDriver __instance)
    {
        if (Multiplayer.Client == null || !hadDesignation.DeclaringType.IsInstanceOfType(__instance)) return;
        // Cancellation must still stop a designated execution after a save or rejoin.
        bool marked = (bool)hadDesignation.GetValue(__instance);
        Scribe_Values.Look(ref marked, "mpKeyzHadDesignation");
        if (Scribe.mode == LoadSaveMode.LoadingVars) hadDesignation.SetValue(__instance, marked);
    }
}
