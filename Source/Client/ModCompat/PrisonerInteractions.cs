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
    private static FieldInfo interaction, hemogen, release;
    private static readonly ConditionalWeakTable<Pawn, Transit> transit = new();
    private sealed class Transit { internal int value, owner; }
    private static Type mode;
    [ThreadStatic] private static int drawing;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "CustomPrisonerInteractions.";
        const string tracker = root + "ExtraInteractionsTracker";
        var plan = new ModPatches(assembly, typeof(PrisonerInteractions));
        setter = plan.Method(tracker, "set_Item", "Void(Pawn,ExtraMode)");
        allowed = plan.Method(root + "CustomPrisonerInteractions", "CanUseExtraMode", "static Boolean(Pawn,ExtraMode)");
        var settings = assembly.GetType(root + "CustomPrisonerInteractionsSettings", true);
        FieldInfo Field(string name) => settings.GetField(name) ?? throw new MissingFieldException(name);
        interaction = Field("DefaultNewValue");
        hemogen = Field("AutoHemogen");
        release = Field("DefaultReleaseValue");
        options = PawnSettings.Register("mpPrisonerDefaults", settings, root + "CustomPrisonerInteractionsMod");
        canUse = plan.Method(root + "CustomPrisonerInteractions", "CanUsePrisonerInteractionMode",
            "static Boolean(Pawn,PrisonerInteractionModeDef)");
        take = plan.Method(tracker, "TryTake", "Boolean(Pawn,ExtraMode&)");
        plan.Native(typeof(Pawn), nameof(Pawn.DeSpawn), nameof(Depart));
        plan.Native(typeof(Pawn), nameof(Pawn.SpawnSetup), postfix: nameof(Arrive));
        plan.Native(typeof(Pawn), nameof(Pawn.ExposeData), postfix: nameof(Expose));
        mode = setter.GetParameters()[1].ParameterType;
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
        int value = __instance.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Release ?
            Convert.ToInt32(release.GetValue(options())) : 0;
        Apply(__instance.pawn, value is 1 or 2 or 13 or 14 ? value : 0);
    }

    private static bool Intercept(Pawn __0, object __1)
    {
        if (!Multiplayer.InInterface) return true;
        if (drawing != 0) return false;
        int value = (int)__1;
        if (value is 1 or 2 or 13 or 14 && __0.HostFaction == Multiplayer.RealPlayerFaction &&
            __0.guest.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Release) Set(__0, value);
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
            __instance.guest.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Release) Apply(__instance, entry.value);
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
        if (value is not (1 or 2 or 13 or 14) || !PlayerRelations.Player(actor) ||
            pawn is not { Spawned: true, IsPrisoner: true, Dead: false } || pawn.HostFaction != actor ||
            pawn.guest.ExclusiveInteractionMode != PrisonerInteractionModeDefOf.Release) return;
        if ((bool)allowed.Invoke(null, [pawn, Enum.ToObject(mode, value)])) Apply(pawn, value);
    }
}
