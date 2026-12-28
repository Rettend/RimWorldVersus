using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;

namespace Multiplayer.Client;

static class OpponentBlueprints
{
    internal static bool IsOpponent(Thing thing, Faction faction) =>
        thing is Blueprint && thing.Faction != null && thing.Faction != faction;

    internal static bool IsReadOnlyInInterface(Thing thing) =>
        Multiplayer.InInterface && IsOpponent(thing, Multiplayer.RealPlayerFaction);

    // Designators and synchronized selection edits use the command's faction.
    // Never use RealPlayerFaction to decide a synchronized mutation.
    internal static bool IsReadOnlyForCurrentFaction(Thing thing) =>
        Multiplayer.Client != null && IsOpponent(thing, Faction.OfPlayer);

    internal static bool HasReadOnlyInstallBlueprint(Designator_Install designator)
    {
        if (Multiplayer.Client == null)
            return false;

        var source = designator.MiniToInstallOrBuildingToReinstall;
        return source != null && (Factions.ColonyGravEngine.Foreign(source) ||
            IsReadOnlyForCurrentFaction(InstallBlueprintUtility.ExistingBlueprintFor(source)));
    }

    // Both native loops skip objects of an unrelated type, including null.
    // Filter their current item, not a copy of the entire selection for every
    // selected storage member. OfPlayer is the command faction during replay.
    internal static object EditableSelectedObject(object selectedObject) =>
        IsReadOnlyForCurrentFaction(selectedObject as Thing) ? null : selectedObject;
}

// Include storage blueprints and mod subclasses: their overrides can add editing
// commands after Blueprint.GetGizmos has already returned.
[HarmonyPatch]
static class OpponentBlueprintGizmosPatch
{
    static IEnumerable<MethodBase> TargetMethods() => typeof(Blueprint).AllSubtypesAndSelf()
        .Select(type => AccessTools.DeclaredMethod(type, nameof(Blueprint.GetGizmos)))
        .Where(method => method != null && !method.IsAbstract);

    static bool Prefix(Blueprint __instance, ref IEnumerable<Gizmo> __result)
    {
        if (!OpponentBlueprints.IsReadOnlyInInterface(__instance))
            return true;

        __result = Enumerable.Empty<Gizmo>();
        return false;
    }
}

[HarmonyPatch]
static class OpponentBlueprintDesignatorAcceptancePatch
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_Cancel), nameof(Designator.CanDesignateThing));
        yield return AccessTools.Method(typeof(Designator_Claim), nameof(Designator.CanDesignateThing));
        yield return AccessTools.Method(typeof(Designator_Forbid), nameof(Designator.CanDesignateThing));
        yield return AccessTools.Method(typeof(Designator_Unforbid), nameof(Designator.CanDesignateThing));
    }

    static void Postfix(Thing t, ref AcceptanceReport __result)
    {
        if (OpponentBlueprints.IsReadOnlyForCurrentFaction(t))
            __result = false;
    }
}

// Reverse designators can invoke DesignateThing directly. Check before the
// general designator sync prefix, and again in the sender's faction on replay.
// Do not guard Destroy: construction and build-over conflicts must still work.
[HarmonyPatch]
static class OpponentBlueprintDesignatorEditPatch
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_Cancel), nameof(Designator.DesignateThing));
        yield return AccessTools.Method(typeof(Designator_Claim), nameof(Designator.DesignateThing));
        yield return AccessTools.Method(typeof(Designator_Forbid), nameof(Designator.DesignateThing));
        yield return AccessTools.Method(typeof(Designator_Unforbid), nameof(Designator.DesignateThing));
    }

    [HarmonyPriority(MpPriority.MpFirst + 1)]
    static bool Prefix(Thing t) => !OpponentBlueprints.IsReadOnlyForCurrentFaction(t);
}

// Reinstall acts on the source building, not its selected blueprint, and cancels
// any previous install blueprint before placing the replacement.
[HarmonyPatch(typeof(Designator_Install), nameof(Designator_Install.CanDesignateCell))]
static class OpponentBlueprintReinstallAcceptancePatch
{
    static bool Prefix(Designator_Install __instance, ref AcceptanceReport __result)
    {
        if (!OpponentBlueprints.HasReadOnlyInstallBlueprint(__instance))
            return true;

        __result = false;
        return false;
    }
}

[HarmonyPatch]
static class OpponentBlueprintReinstallEditPatch
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_Install), nameof(Designator_Install.ProcessInput));
        yield return AccessTools.Method(typeof(Designator_Install), nameof(Designator_Install.DesignateSingleCell));
    }

    [HarmonyPriority(MpPriority.MpFirst + 1)]
    static bool Prefix(Designator_Install __instance) => !OpponentBlueprints.HasReadOnlyInstallBlueprint(__instance);
}

// An owner's style/link command must not edit opponent blueprints in a mixed
// selection. Filter the local read, not the real selection or a simulation setter.
[HarmonyPatch]
static class OpponentBlueprintSelectedEditsPatch
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Blueprint_Build), nameof(Blueprint_Build.ChangeStyleOfAllSelected));
        yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(StorageGroupUtility), nameof(StorageGroupUtility.StorageGroupMemberGizmos)));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var selectedObject = AccessTools.PropertyGetter(typeof(List<object>.Enumerator), nameof(List<object>.Enumerator.Current));
        var editableObject = AccessTools.Method(typeof(OpponentBlueprints), nameof(OpponentBlueprints.EditableSelectedObject));

        int filtered = 0;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.Calls(selectedObject))
            {
                yield return new CodeInstruction(OpCodes.Call, editableObject);
                filtered++;
            }
        }
        if (filtered != 1)
            throw new InvalidOperationException($"Expected one selected-object loop, found {filtered}.");
    }
}

// Only change the condition that draws the X. The faction's forbidden state and
// all construction/hauling checks remain untouched, including the owner's X.
[HarmonyPatch(typeof(CompForbiddable), nameof(CompForbiddable.UpdateOverlayHandle))]
static class OpponentBlueprintForbiddenOverlayPatch
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var forbidden = AccessTools.Field(typeof(CompForbiddable), nameof(CompForbiddable.forbiddenInt));
        var showOverlay = AccessTools.Method(typeof(OpponentBlueprintForbiddenOverlayPatch), nameof(ShowOverlay));

        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.LoadsField(forbidden))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, showOverlay);
            }
        }
    }

    static bool ShowOverlay(bool forbidden, CompForbiddable comp) =>
        forbidden && !(Multiplayer.Client != null && OpponentBlueprints.IsOpponent(comp.parent, Multiplayer.RealPlayerFaction));
}
