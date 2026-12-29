using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(GizmoGridDrawer), nameof(GizmoGridDrawer.DrawGizmoGridFor))]
static class OwnedGizmos
{
    static readonly Dictionary<Faction, bool> living = new();
    static int frame = -1;

    static bool Living(Faction faction)
    {
        if (!PlayerRelations.Player(faction)) return false;
        if (!living.TryGetValue(faction, out var active))
            living[faction] = active = PlayerRelations.Participating(faction);
        return active;
    }

    static IEnumerable<Gizmo> Get(ISelectable selected)
    {
        if (selected is Zone zone && ForeignZones.Foreign(zone)) return ForeignZones.Settings(zone);
        if (!PlayerRelations.Active || selected is not Thing thing) return selected.GetGizmos();
        var actor = Faction.OfPlayer;
        var owner = CommandTarget.Owner(thing);
        if (!PlayerRelations.Pair(actor, owner)) return selected.GetGizmos();
        if (frame != Time.frameCount)
        {
            frame = Time.frameCount;
            living.Clear();
        }
        if (!Living(owner)) return selected.GetGizmos();

        if (thing is Building or Blueprint && Living(actor) && PlayerRelations.Allied(actor, owner))
        {
            if (BuildingAccess.Shareable(thing)) return thing is Blueprint plan ? PlanControls(plan) : thing.GetGizmos();
            if (thing is Building building && !building.def.building.neverBuildable)
            {
                var glower = building.GetComp<CompGlower>();
                var copy = BuildCopyCommandUtility.BuildCopyCommand(building.def, building.Stuff,
                    building.StyleSourcePrecept as Precept_Building, building.StyleDef, true,
                    glower?.HasGlowColorOverride == true ? glower.GlowColor : null);
                if (copy != null) return new Gizmo[] { copy };
            }
        }

        if (thing is Pawn && actor != thing.Faction && Living(actor) && Living(thing.Faction))
            return new Gizmo[] { RelationMenu.Command(thing.Faction) };
        return Array.Empty<Gizmo>();
    }

    static IEnumerable<Gizmo> PlanControls(Blueprint plan)
    {
        foreach (var gizmo in plan.GetGizmos())
        {
            if (gizmo is Command command && command.hotKey == KeyBindingDefOf.Misc11)
            {
                var source = plan is Blueprint_Install install ? install.ThingToInstall : plan;
                var glower = source.TryGetComp<CompGlower>();
                yield return BuildCopyCommandUtility.BuildCopyCommand(plan.EntityToBuild(), plan.EntityToBuildStuff(),
                    source.StyleSourcePrecept as Precept_Building, plan.EntityToBuildStyle(), true,
                    plan is Blueprint_Build build ? build.glowerColorOverride :
                        glower?.HasGlowColorOverride == true ? glower.GlowColor : null) ?? command;
                continue;
            }
            yield return gizmo;
        }
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(ISelectable), nameof(ISelectable.GetGizmos));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(original))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(OwnedGizmos), nameof(Get));
            }
            yield return instruction;
        }
    }
}

[HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.ThingStyleDefNonPreceptSource), MethodType.Getter)]
static class CopyBuildingStyle
{
    static bool Prefix(Designator_Build __instance, ref ThingStyleDef __result)
    {
        if (!PlayerRelations.Active || !__instance.styleOverridden) return true;
        __result = __instance.styleDef;
        return false;
    }
}

// Ritual and active ritual cancellation commands come from Thing, below the building and its comps.
[HarmonyPatch(typeof(Thing), nameof(Thing.GetGizmos))]
static class AlliedRitualGizmos
{
    static bool Prefix(Thing __instance, ref IEnumerable<Gizmo> __result)
    {
        if (__instance is not (Building or Blueprint) || !PlayerRelations.Active ||
            !PlayerRelations.Allied(Faction.OfPlayer, __instance.Faction)) return true;
        __result = Array.Empty<Gizmo>();
        return false;
    }
}

[HarmonyPatch]
static class AlliedBuildingControls
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(Building), typeof(Frame), typeof(Blueprint_Build), typeof(Blueprint_Install),
                     typeof(Building_Door), typeof(Building_Bed), typeof(Building_OutfitStand) })
            yield return AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(type, nameof(Thing.GetGizmos)));
        foreach (var type in new[] { typeof(CompFlickable), typeof(CompForbiddable), typeof(CompPower), typeof(CompGlower),
                     typeof(CompRefuelable), typeof(CompLongRangeMineralScanner), typeof(CompAtomizer),
                     typeof(CompGenepackContainer), typeof(CompSubstructureFootprint) })
            yield return AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(type, nameof(ThingComp.CompGetGizmosExtra)));
        foreach (var type in new[] { typeof(Building_Storage), typeof(Blueprint_Storage), typeof(Frame),
                     typeof(Building_OutfitStand), typeof(Building_Bookcase) })
            yield return AccessTools.PropertyGetter(type, "RimWorld.IStorageGroupMember.ShowRenameButton");
        yield return AccessTools.PropertyGetter(typeof(ITab_Storage), nameof(ITab_Storage.IsVisible));
        yield return AccessTools.PropertyGetter(typeof(ITab_ContentsBase), nameof(ITab_ContentsBase.IsVisible));
        foreach (var type in new[] { typeof(Designator_Cancel), typeof(Designator_Uninstall),
                     typeof(Designator_PaintBuilding), typeof(Designator_RemovePaint) })
            yield return AccessTools.DeclaredMethod(type, nameof(Designator.CanDesignateThing));
        // Vanilla claims a foreign building when uninstalling it.
        yield return AccessTools.DeclaredMethod(typeof(Designator_Uninstall), nameof(Designator.DesignateThing));
    }

    static Faction Controller(Thing thing) =>
        BuildingAccess.Shared(thing, Faction.OfPlayer) ? Faction.OfPlayer : thing.Faction;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var faction = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
        var forbidden = AccessTools.Field(typeof(CompForbiddable), nameof(CompForbiddable.forbiddenInt));
        foreach (var instruction in instructions)
        {
            // The toggle description reads the raw field, while its check mark uses the getter.
            if (instruction.LoadsField(forbidden))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.PropertyGetter(typeof(CompForbiddable), nameof(CompForbiddable.Forbidden));
            }
            else if (instruction.Calls(faction))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(AlliedBuildingControls), nameof(Controller));
            }
            yield return instruction;
        }
    }
}

[HarmonyPatch(typeof(CompAssignableToPawn_Grave), nameof(CompAssignableToPawn_Grave.ShouldShowAssignmentGizmo))]
static class GraveAssignment
{
    static void Postfix(CompAssignableToPawn_Grave __instance, ref bool __result)
    {
        if (__result && PlayerRelations.Pair(__instance.parent.Faction, Faction.OfPlayer)) __result = false;
    }
}

[HarmonyPatch]
static class AlliedDefenseControls
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(Building_Trap), "CanSetAutoRearm");
        yield return AccessTools.PropertyGetter(typeof(Building_TurretGun), "PlayerControlled");
    }

    static void Postfix(Building __instance, ref bool __result)
    {
        if (__result || !Multiplayer.InInterface || !BuildingAccess.Shared(__instance, Faction.OfPlayer)) return;
        __result = __instance is Building_TurretGun gun ? !gun.MannedByNonColonist && !gun.IsActivable :
            __instance.def.blueprintDef != null && __instance.def.IsResearchFinished;
    }
}
