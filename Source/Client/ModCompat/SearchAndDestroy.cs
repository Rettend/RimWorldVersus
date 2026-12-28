using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class SearchAndDestroy
{
    private static FieldInfo store, enabled;
    private static object inactive;
    [ThreadStatic] private static Pawn searching;

    internal static ModPatches Resolve(Assembly assembly)
    {
        if (assembly.ManifestModule.ModuleVersionId != new Guid("6ab6cddd-92cc-4107-af0e-4f4a977f2c36"))
            throw new InvalidOperationException("Unreviewed Search and Destroy build; check orders and targeting.");

        const string root = "SearchAndDestroy.";
        const string storage = root + "Storage.ExtendedDataStorage";
        const string hooks = root + "Harmony.";
        const string gizmos = hooks + "Pawn_DraftController_GetGizmos";
        const string fight = root + "JobGiver_AIFightEnemiesShortExp";
        var plan = new ModPatches(assembly, typeof(SearchAndDestroy));
        store = assembly.GetType(storage, true).GetField("_store", BindingFlags.Instance | BindingFlags.NonPublic);
        enabled = assembly.GetType(root + "Storage.ExtendedPawnData", true).GetField("SD_enabled");
        if (store?.FieldType.ToString() != "System.Collections.Generic.Dictionary`2[System.Int32,SearchAndDestroy.Storage.ExtendedPawnData]" ||
            enabled?.FieldType.FullName != "System.Boolean")
            throw new InvalidOperationException("Unexpected Search and Destroy pawn storage.");

        plan.Add(storage, "GetExtendedDataFor", "ExtendedPawnData(Pawn)", prefix: nameof(Read));
        plan.Add(gizmos, "Postfix", "static Void(IEnumerable`1&,Pawn_DraftController)", prefix: nameof(Show));
        foreach (var mode in new[] { "Melee", "Ranged" })
            plan.Add(gizmos, "CreateGizmo_SearchAndDestroy_" + mode, "static Gizmo(Pawn_DraftController)", postfix: nameof(Wire));
        plan.sync = AccessTools.Method(typeof(SearchAndDestroy), nameof(SetEnabled));

        plan.Add(hooks + "Pawn_DraftController_set_Drafted", "Postfix", "static Void(Pawn_DraftController)", prefix: nameof(Undraft));
        plan.Add(hooks + "Pawn_JobTracker_DetermineNextJob", "Postfix", "static Void(Pawn_JobTracker,ThinkResult&)", prefix: nameof(KeepOrders));
        plan.Add(hooks + "JobGiver_Orders_TryGiveJob", "Postfix", "static Void(Pawn,Job)", prefix: nameof(Simulation));
        plan.Add(fight, "TryGiveJob", "Job(Pawn)", prefix: nameof(BeginSearch), finalizer: nameof(EndSearch));
        plan.Add(root + "JobGiver_GoWithinRangeOfHostile", "TryGiveJob", "Job(Pawn)", prefix: nameof(BeginSearch), finalizer: nameof(EndSearch));
        plan.Add(fight, "ExtraTargetValidator", "Boolean(Pawn,Thing)", prefix: nameof(ValidateTarget));
        plan.Native(typeof(AttackTargetsCache), nameof(AttackTargetsCache.GetPotentialTargetsFor), postfix: nameof(OrderTargets));
        return plan;
    }

    private static bool Simulation() => !Multiplayer.InInterface;

    // The mod clears queued orders before reading the one it wants, which loses all of them.
    private static bool KeepOrders() => Multiplayer.Client == null;

    // Only the synchronized setter inserts records. Think nodes and gizmos can both query missing pawns.
    private static bool Read(object ____store, Pawn __0, ref object __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = Lookup((IDictionary)____store, __0.thingIDNumber);
        return false;
    }

    private static IDictionary Records() => Find.World?.GetComponent(store.DeclaringType) is { } component
        ? (IDictionary)store.GetValue(component) : null;

    private static object Lookup(IDictionary records, int id) =>
        records[id] ?? (inactive ??= Activator.CreateInstance(enabled.DeclaringType));

    private static bool Active(object record) => record != null && (bool)enabled.GetValue(record);

    private static bool Change(IDictionary records, int id, bool desired)
    {
        var record = records[id];
        if (Active(record) == desired) return false;
        if (record == null) records[id] = record = Activator.CreateInstance(enabled.DeclaringType);
        enabled.SetValue(record, desired);
        return true;
    }

    private static bool Undraft(Pawn_DraftController __0)
    {
        if (Multiplayer.Client == null) return true;
        if (!Multiplayer.InInterface && !__0.Drafted && Records() is { } records)
            Change(records, __0.pawn.thingIDNumber, false);
        return false;
    }

    private static bool Controlled(Pawn pawn, Faction actor) =>
        PlayerRelations.Player(actor) && pawn is { Spawned: true, Dead: false, Drafted: true, jobs: not null,
            equipment: not null, playerSettings: not null } && pawn.Faction == actor && !pawn.IsPrisoner &&
        !pawn.InMentalState && pawn.IsPlayerControlled && !pawn.WorkTagIsDisabled(WorkTags.Violent);

    private static bool Show(Pawn_DraftController __1) =>
        Multiplayer.Client == null || Controlled(__1.pawn, Multiplayer.RealPlayerFaction);

    private static bool Ranged(Pawn pawn) => pawn.equipment.Primary?.def.IsMeleeWeapon == false;

    private static void Wire(Pawn_DraftController __0, Gizmo __result)
    {
        if (Multiplayer.Client == null) return;
        var pawn = __0.pawn;
        bool ranged = Ranged(pawn);
        var command = (Command_Toggle)__result;
        command.isActive = () => Active(Records()?[pawn.thingIDNumber]);
        command.toggleAction = () => SetEnabled(pawn, !command.isActive(), ranged);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetEnabled(Pawn pawn, bool desired, bool ranged)
    {
        if (!Controlled(pawn, TickPatch.currentExecutingCmdFaction) || pawn.Downed || desired && ranged != Ranged(pawn)) return;
        if (desired && ranged)
        {
            var verb = pawn.equipment.PrimaryEq?.PrimaryVerb;
            if (verb == null || verb.verbProps.IsMeleeAttack || verb.verbProps.onlyManualCast || !verb.Available()) return;
        }
        else if (desired && (!pawn.kindDef.canMeleeAttack || pawn.meleeVerbs.GetUpdatedAvailableVerbsList(false).Count == 0)) return;

        if (Records() is { } records && Change(records, pawn.thingIDNumber, desired))
            pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, true);
    }

    private sealed record Search(Pawn Previous, FactionMapScope Scope, HostilityResponseMode Response);

    private static bool BeginSearch(Pawn __0, out Search __state)
    {
        __state = null;
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.InInterface || !__0.Spawned || !PlayerRelations.Player(__0.Faction) || __0.playerSettings == null) return false;
        __state = new Search(searching, new FactionMapScope(__0.Map, __0.Faction), __0.playerSettings.hostilityResponse);
        searching = __0;
        if (!Controlled(__0, __0.Faction) || __0.Downed) return false;
        if (__0.mindState.enemyTarget is { } old && !Hostile(__0, old)) __0.mindState.enemyTarget = null;
        return true;
    }

    private static void EndSearch(Pawn __0, Search __state)
    {
        if (__state == null) return;
        searching = __state.Previous;
        __0.playerSettings.hostilityResponse = __state.Response;
        __state.Scope.Dispose();
    }

    private static bool Hostile(Pawn pawn, Thing target) =>
        target.Spawned && target.Map == pawn.Map && (target.Faction?.IsPlayer != true || pawn.Faction.HostileTo(target.Faction)) &&
        pawn.HostileTo(target);

    private static bool ValidateTarget(Pawn __0, Thing __1, ref bool __result)
    {
        if (!PlayerRelations.Active || __1.Faction?.IsPlayer != true) return true;
        __result = Hostile(__0, __1);
        return false;
    }

    private static void OrderTargets(IAttackTargetSearcher __0, List<IAttackTarget> __result)
    {
        if (searching == null || __0 != searching) return;
        // Both nearest-target ties and vanilla weighted shooting depend on hash-set enumeration.
        __result.RemoveAll(t => !Hostile(searching, t.Thing));
        __result.Sort((a, b) => a.Thing.thingIDNumber.CompareTo(b.Thing.thingIDNumber));
    }
}
