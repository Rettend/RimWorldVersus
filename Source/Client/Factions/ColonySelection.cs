using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class ColonySelection
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Designator_MechControlGroup), nameof(Designator_MechControlGroup.ProcessInput));
        yield return AccessTools.Method(typeof(Designator_MechControlGroup), nameof(Designator_MechControlGroup.CanDesignateThing));
    }

    static bool Prefix(ref List<object> __state)
    {
        if (!PlayerRelations.Active) return true;
        __state = Find.Selector.selected;
        var actor = Faction.OfPlayer;
        var mechs = __state.FindAll(t => t is Pawn pawn && pawn.Faction == actor &&
            pawn.IsColonyMech && pawn.GetOverseer()?.Faction == actor);
        Find.Selector.selected = mechs;
        return mechs.Count != 0;
    }

    static void Finalizer(List<object> __state)
    {
        if (__state != null) Find.Selector.selected = __state;
    }
}

[HarmonyPatch(typeof(CompGlower), nameof(CompGlower.ExtraSelectedGlowers))]
static class OwnGlowers
{
    static void Postfix(ref List<CompGlower> __result)
    {
        if (PlayerRelations.Active)
            __result = __result.FindAll(g => g.parent.Faction == Faction.OfPlayer);
    }
}
