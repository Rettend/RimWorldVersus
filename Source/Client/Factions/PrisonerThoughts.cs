using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap))]
static class PrisonerExit
{
    internal static Faction Captor(Pawn pawn) =>
        PlayerRelations.Active && pawn.IsPrisoner && PlayerRelations.Player(pawn.HostFaction) ? pawn.HostFaction : null;

    internal static Faction OwnershipFaction(Faction captor) => captor ?? Faction.OfPlayer;

    internal static void NotifyEscape(Pawn prisoner, Faction captor)
    {
        using var scope = captor == null ? null : new FactionMapScope(prisoner.MapHeld, captor);
        GuestUtility.Notify_PrisonerEscaped(prisoner);
    }

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var host = AccessTools.PropertyGetter(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.HostFaction));
        var player = AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer));
        var escaped = AccessTools.Method(typeof(GuestUtility), nameof(GuestUtility.Notify_PrisonerEscaped));
        var captor = generator.DeclareLocal(typeof(Faction));
        yield return new CodeInstruction(OpCodes.Ldarg_0);
        yield return CodeInstruction.Call(typeof(PrisonerExit), nameof(Captor));
        yield return new CodeInstruction(OpCodes.Stloc, captor);

        // Only change the host comparison guarding UnclaimAll and the escape notification.
        bool afterHost = false;
        int ownership = 0, notifications = 0;
        foreach (var instruction in instructions)
        {
            if (afterHost && instruction.Calls(player))
            {
                yield return new CodeInstruction(OpCodes.Ldloc, captor).MoveLabelsFrom(instruction);
                instruction.operand = AccessTools.Method(typeof(PrisonerExit), nameof(OwnershipFaction));
                ownership++;
            }
            else if (instruction.Calls(escaped))
            {
                yield return new CodeInstruction(OpCodes.Ldloc, captor).MoveLabelsFrom(instruction);
                instruction.operand = AccessTools.Method(typeof(PrisonerExit), nameof(NotifyEscape));
                notifications++;
            }
            afterHost = instruction.Calls(host);
            yield return instruction;
        }
        if (ownership != 1 || notifications != 1)
            throw new InvalidOperationException("Expected one prisoner ownership check and one escape notification.");
    }
}

[HarmonyPatch(typeof(PawnDiedOrDownedThoughtsUtility), nameof(PawnDiedOrDownedThoughtsUtility.TryGiveThoughts),
    typeof(Pawn), typeof(DamageInfo?), typeof(PawnDiedOrDownedThoughtsKind))]
static class PrisonerDeath
{
    internal static void Prefix(Pawn victim, PawnDiedOrDownedThoughtsKind thoughtsKind, ref FactionMapScope __state)
    {
        if (thoughtsKind == PawnDiedOrDownedThoughtsKind.Died && PrisonerExit.Captor(victim) is { } captor)
            __state = new FactionMapScope(victim.MapHeld, captor);
    }

    internal static void Finalizer(FactionMapScope __state) => __state?.Dispose();

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var get = AccessTools.Method(typeof(PawnDiedOrDownedThoughtsUtility), nameof(PawnDiedOrDownedThoughtsUtility.GetThoughts));
        int matches = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(get))
            {
                instruction.operand = AccessTools.Method(typeof(PrisonerDeath), nameof(PersonalThoughts));
                matches++;
            }
            yield return instruction;
        }
        if (matches != 1) throw new InvalidOperationException("Expected one personal thought calculation.");
    }

    static void PersonalThoughts(Pawn victim, DamageInfo? dinfo, PawnDiedOrDownedThoughtsKind kind,
        List<IndividualThoughtToAdd> individual, List<ThoughtToAddToAll> all)
    {
        // KnowColonistDied checks the victim's faction; the subsequent history events belong to the captor.
        using var scope = kind == PawnDiedOrDownedThoughtsKind.Died && PrisonerExit.Captor(victim) is { } captor &&
            PlayerRelations.Pair(victim.Faction, captor) ? new FactionMapScope(victim.MapHeld, victim.Faction) : null;
        PawnDiedOrDownedThoughtsUtility.GetThoughts(victim, dinfo, kind, individual, all);
    }
}