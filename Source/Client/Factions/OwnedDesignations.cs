using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class OwnedDesignations
{
    internal static readonly Type[] Designators =
    [
        typeof(Designator_EjectFuel), typeof(Designator_Open), typeof(Designator_Uninstall),
        typeof(Designator_Strip), typeof(Designator_ExtractSkull), typeof(Designator_ExtractTree), typeof(Designator_PlantsCut),
        typeof(Designator_Haul), typeof(Designator_FillIn), typeof(Designator_PaintBuilding),
        typeof(Designator_RemovePaint), typeof(Designator_ReleaseAnimalToWild), typeof(Designator_Slaughter),
        typeof(Designator_Hunt), typeof(Designator_Tame), typeof(Designator_Adopt)
    ];

    internal static bool Allowed(Thing thing, Faction actor)
    {
        if (thing == null) return false;
        if (thing.def.category == ThingCategory.Item) return NeutralItems.Owner(thing, actor) == null;
        var target = thing is Corpse corpse ? corpse.InnerPawn : thing.GetInnerIfMinified();
        var owner = CommandTarget.Owner(target);
        if (owner == actor) return true;
        return target is Building or Blueprint
            ? !BuildingAccess.Living(owner) || BuildingAccess.Shared(target, actor)
            : !PlayerRelations.Participating(owner);
    }

    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in Designators)
            yield return AccessTools.DeclaredMethod(type, nameof(Designator.CanDesignateThing));
    }

    static bool Prefix(Thing __0, ref AcceptanceReport __result)
    {
        if (!PlayerRelations.Active || Allowed(__0, TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer)) return true;
        __result = NeutralItems.Owner(__0, TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer) is { } owner
            ? NeutralItems.Reason(owner) : (AcceptanceReport)false;
        return false;
    }
}

[HarmonyPatch]
static class OwnedDesignationOrders
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in OwnedDesignations.Designators)
            yield return AccessTools.DeclaredMethod(type, nameof(Designator.DesignateThing));
    }

    // Reverse commands and replay call DesignateThing without checking acceptance again.
    [HarmonyPriority(MpPriority.MpFirst + 1)]
    static bool Prefix(Thing __0) => !PlayerRelations.Active ||
        OwnedDesignations.Allowed(__0, TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer);
}
