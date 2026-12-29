using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PrisonerInteractions
{
    private static MethodInfo setter, allowed, canUse, take;
    private static Func<ModSettings> options;
    private static FieldInfo interaction, hemogen, release, convert, crisis;
    private static readonly ConditionalWeakTable<Pawn, Transit> transit = new();
    private sealed class Transit { internal int value, owner; }
    private static Type mode;
    private enum Extra
    {
        Undefined, None, ReleaseWhenHealthy, Recruit, Release, Enslave, Kill, ReduceResistanceThenRecruit,
        ReduceWillThenEnslave, ReduceResistanceThenRelease, ReduceResistanceThenKill, ReduceResistance,
        ReduceWill, ReleaseWhenAbleToWalk, ReleaseWhenNotGuilty
    }
    [ThreadStatic] private static int drawing;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = Plan(assembly);
        options = PawnSettings.Register("mpPrisonerDefaults", release.DeclaringType, root + "CustomPrisonerInteractionsMod");
        return plan;
    }

    private const string root = "CustomPrisonerInteractions.";

    private static ModPatches Plan(Assembly assembly)
    {
        const string tracker = root + "ExtraInteractionsTracker";
        var plan = new ModPatches(assembly, typeof(PrisonerInteractions));
        setter = plan.Method(tracker, "set_Item", "Void(Pawn,ExtraMode)");
        allowed = plan.Method(root + "CustomPrisonerInteractions", "CanUseExtraMode", "static Boolean(Pawn,ExtraMode)");
        var settings = assembly.GetType(root + "CustomPrisonerInteractionsSettings", true);
        FieldInfo Field(string name) => settings.GetField(name) ?? throw new MissingFieldException(name);
        interaction = Field("DefaultNewValue");
        hemogen = Field("AutoHemogen");
        release = Field("DefaultReleaseValue");
        convert = Field("DefaultConvertValue");
        crisis = assembly.GetType(root + "CustomPrisonerInteractions", true).GetField("PawnWithIdeologyCrisis")
            ?? throw new MissingFieldException("PawnWithIdeologyCrisis");
        plan.Add(root + "Pawn_IdeoTracker_IdeoConversionAttempt", "Postfix", "static Void(Boolean,Pawn)", nameof(Converted));
        plan.Add(root + "RitualOutcomeEffectWorker_Conversion_Apply", "Postfix", "static Void(LordJob_Ritual,Ideo)", nameof(Ritual));
        canUse = plan.Method(root + "CustomPrisonerInteractions", "CanUsePrisonerInteractionMode",
            "static Boolean(Pawn,PrisonerInteractionModeDef)");
        take = plan.Method(tracker, "TryTake", "Boolean(Pawn,ExtraMode&)");
        plan.Native(typeof(Pawn), nameof(Pawn.DeSpawn), nameof(Depart));
        plan.Native(typeof(Pawn), nameof(Pawn.SpawnSetup), postfix: nameof(Arrive));
        plan.Native(typeof(Pawn), nameof(Pawn.ExposeData), postfix: nameof(Expose));
        mode = setter.GetParameters()[1].ParameterType;
        foreach (var value in Enum.GetValues<Extra>())
            if (mode.GetField(value.ToString())?.GetRawConstantValue() is not int id || id != (int)value)
                throw new InvalidOperationException("Unexpected prisoner interaction: " + value);
        plan.Add(root + "ITab_Pawn_Visitor_FillTab", "Postfix", "static Void(Vector2&,Tuple`2)",
            nameof(Begin), finalizer: nameof(End));
        plan.Add(tracker, "set_Item", "Void(Pawn,ExtraMode)", nameof(Intercept));
        plan.Add(root + "CustomPrisonerInteractions", "TryMigrateExtraInteraction",
            "static Boolean(Pawn,ExtraMode&)", nameof(SinglePlayer));
        plan.Add(root + "Pawn_GuestTracker_CapturedBy", "Postfix", "static Void(Pawn_GuestTracker,Pawn&,Pawn)", nameof(Captured));
        plan.Add(root + "ITab_Pawn_Visitor_FillTab", "Prefix", "static Void(Tuple`2&)", nameof(Show));
        plan.Native(typeof(Pawn_GuestTracker), nameof(Pawn_GuestTracker.SetExclusiveInteraction), postfix: nameof(Reset));
        plan.sync = AccessTools.Method(typeof(PrisonerInteractions), nameof(Set));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static void Begin() => drawing++;
    private static void End() => drawing--;

    private static bool Show() => SinglePlayer() || Find.Selector.SingleSelectedThing is Pawn { IsPrisoner: true } p &&
        p.HostFaction == Multiplayer.RealPlayerFaction;

    private static bool Captured(Pawn __1)
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.InInterface || !__1.IsPrisoner || !PlayerRelations.Player(__1.HostFaction)) return false;
        var settings = options();
        var map = __1.MapHeld;
        map.PushFaction(__1.HostFaction, force: true);
        try
        {
            Apply(__1, 0);
            if ((bool)hemogen.GetValue(settings) && ModsConfig.BiotechActive && __1.genes?.HasActiveGene(GeneDefOf.Hemogenic) != true)
                __1.guest.ToggleNonExclusiveInteraction(PrisonerInteractionModeDefOf.HemogenFarm, true);
            if (interaction.GetValue(settings) is PrisonerInteractionModeDef def && !def.isNonExclusiveInteraction &&
                (bool)canUse.Invoke(null, [__1, def])) __1.guest.SetExclusiveInteraction(def);
        }
        finally { map.PopFaction(); }
        return false;
    }

    private static void Reset(Pawn_GuestTracker __instance)
    {
        if (SinglePlayer() || Multiplayer.InInterface || !__instance.IsPrisoner || !PlayerRelations.Player(__instance.pawn.HostFaction)) return;
        var pawn = __instance.pawn;
        bool converting = __instance.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Convert;
        if (converting) __instance.ideoForConversion = pawn.HostFaction.ideos?.PrimaryIdeo;
        int value = Convert.ToInt32((converting ? convert : release).GetValue(options()));
        Apply(pawn, Matches(pawn, value) && (bool)allowed.Invoke(null, [pawn, Enum.ToObject(mode, value)]) ? value : 0);
    }

    private static bool Matches(Pawn pawn, int value) =>
        pawn.guest.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Release ? value is 1 or 2 or 13 or 14 :
        pawn.guest.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Convert && value is >= 1 and <= 12;

    private static bool Converted(bool __0, Pawn __1)
    {
        if (SinglePlayer()) return true;
        if (__0 && crisis.GetValue(null) != __1) FollowUp(__1);
        return false;
    }

    private static bool Ritual(LordJob_Ritual __0, Ideo __1)
    {
        if (SinglePlayer()) return true;
        var pawn = __0.PawnWithRole("convertee");
        if (pawn?.Ideo != __1) FollowUp(pawn);
        return false;
    }

    private static void FollowUp(Pawn pawn)
    {
        if (Multiplayer.InInterface || pawn is not { IsPrisoner: true, Spawned: true } ||
            !PlayerRelations.Player(pawn.HostFaction) || pawn.guest.ExclusiveInteractionMode != PrisonerInteractionModeDefOf.Convert ||
            pawn.Ideo != pawn.guest.ideoForConversion ||
            pawn.Map.GetComponent(setter.DeclaringType) is not { } tracker) return;
        using var scope = new FactionMapScope(pawn.Map, pawn.HostFaction);
        object[] args = [pawn, null];
        if (!(bool)take.Invoke(tracker, args)) return;
        var next = (Extra)Convert.ToInt32(args[1]) switch
        {
            Extra.Recruit or Extra.ReduceResistanceThenRecruit => PrisonerInteractionModeDefOf.AttemptRecruit,
            Extra.Release or Extra.ReduceResistanceThenRelease => PrisonerInteractionModeDefOf.Release,
            Extra.Enslave or Extra.ReduceWillThenEnslave => PrisonerInteractionModeDefOf.Enslave,
            Extra.Kill or Extra.ReduceResistanceThenKill => PrisonerInteractionModeDefOf.Execution,
            _ => null
        };
        if (next != null) pawn.guest.SetExclusiveInteraction(next);
    }

    private static bool Intercept(Pawn __0, object __1)
    {
        if (!Multiplayer.InInterface) return true;
        if (drawing != 0) return false;
        int value = (int)__1;
        if (__0.HostFaction == Multiplayer.RealPlayerFaction && Matches(__0, value)) Set(__0, value);
        return false;
    }

    private static void Depart(Pawn __instance)
    {
        if (SinglePlayer() || !__instance.IsPrisoner || !PlayerRelations.Player(__instance.HostFaction) ||
            __instance.Map?.GetComponent(setter.DeclaringType) is not { } tracker) return;
        object[] args = [__instance, null];
        if ((bool)take.Invoke(tracker, args)) Carry(__instance, Convert.ToInt32(args[1]));
    }

    private static void Carry(Pawn pawn, int value)
    {
        var entry = transit.GetOrCreateValue(pawn);
        entry.value = value;
        entry.owner = pawn.HostFaction.loadID;
    }

    private static void Arrive(Pawn __instance)
    {
        if (SinglePlayer() || !transit.TryGetValue(__instance, out var entry)) return;
        transit.Remove(__instance);
        if (__instance.IsPrisoner && __instance.HostFaction?.loadID == entry.owner &&
            Matches(__instance, entry.value)) Apply(__instance, entry.value);
    }

    private static void Expose(Pawn __instance)
    {
        if (SinglePlayer()) return;
        transit.TryGetValue(__instance, out var entry);
        int value = entry?.value ?? 0, owner = entry?.owner ?? 0;
        Scribe_Values.Look(ref value, "mpReleaseMode");
        Scribe_Values.Look(ref owner, "mpReleaseOwner");
        if (Scribe.mode == LoadSaveMode.LoadingVars && value != 0)
            transit.Add(__instance, new Transit { value = value, owner = owner });
    }

    private static void Apply(Pawn pawn, int value)
    {
        if (pawn?.Map?.GetComponent(setter.DeclaringType) is { } tracker)
            setter.Invoke(tracker, [pawn, Enum.ToObject(mode, value)]);
        else if (pawn?.HostFaction != null) Carry(pawn, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Set(Pawn pawn, int value)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) ||
            pawn is not { Spawned: true, IsPrisoner: true, Dead: false } || pawn.HostFaction != actor ||
            !Matches(pawn, value)) return;
        if ((bool)allowed.Invoke(null, [pawn, Enum.ToObject(mode, value)])) Apply(pawn, value);
    }
}
