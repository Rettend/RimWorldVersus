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
    private static MethodInfo setter, allowed;
    private static Type mode;
    private static object defaults;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "CustomPrisonerInteractions.";
        const string tracker = root + "ExtraInteractionsTracker";
        var plan = new ModPatches(assembly, typeof(PrisonerInteractions));
        setter = plan.Method(tracker, "set_Item", "Void(Pawn,ExtraMode)");
        allowed = plan.Method(root + "CustomPrisonerInteractions", "CanUseExtraMode", "static Boolean(Pawn,ExtraMode)");
        mode = setter.GetParameters()[1].ParameterType;
        var settings = assembly.GetType(root + "CustomPrisonerInteractionsSettings", true);
        defaults = Activator.CreateInstance(settings);
        settings.GetField("DefaultNewValue").SetValue(defaults, PrisonerInteractionModeDefOf.MaintainOnly);
        plan.Add(root + "CustomPrisonerInteractionsMod", "get_Settings",
            "CustomPrisonerInteractionsSettings()", nameof(Defaults));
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

    private static bool Defaults(ref object __result)
    {
        if (SinglePlayer()) return true;
        __result = defaults;
        return false;
    }

    private static bool Show() => SinglePlayer() || Find.Selector.SingleSelectedThing is Pawn { IsPrisoner: true } p &&
        p.HostFaction == Multiplayer.RealPlayerFaction;

    private static bool Captured(Pawn __1)
    {
        if (SinglePlayer()) return true;
        Apply(__1, 0);
        return false;
    }

    private static void Reset(Pawn_GuestTracker __instance)
    {
        if (!SinglePlayer() && !Multiplayer.InInterface && __instance.ExclusiveInteractionMode != PrisonerInteractionModeDefOf.Release)
            Apply(__instance.pawn, 0);
    }

    private static bool Intercept(Pawn __0, object __1)
    {
        if (!Multiplayer.InInterface) return true;
        int value = (int)__1;
        if (value is 1 or 2 or 13 or 14 && __0.HostFaction == Multiplayer.RealPlayerFaction &&
            __0.guest.ExclusiveInteractionMode == PrisonerInteractionModeDefOf.Release) Set(__0, value);
        return false;
    }

    private static void Apply(Pawn pawn, int value)
    {
        if (pawn?.Map?.GetComponent(setter.DeclaringType) is { } tracker)
            setter.Invoke(tracker, [pawn, Enum.ToObject(mode, value)]);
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
