using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class TreatDyingFirst
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "TreatDyingFirst.";
        var plan = new ModPatches(assembly, typeof(TreatDyingFirst));
        var settings = assembly.GetType(root + "TreatDyingFirstSettings", true);
        plan.Add(root + "WorkGiver_Tend_PotentialWorkThingsGlobal_Patch", "Postfix",
            "static Void(IEnumerable`1&,Pawn)", nameof(Filter), change: il => FixedPawnSettings.Pin(il, settings));
        plan.Add(root + "PriorityCalculator", "ShouldIncludePawn", "static Boolean(Pawn)",
            change: il => FixedPawnSettings.Pin(il, settings, 2));
        return plan;
    }

    private static void Filter(ref IEnumerable<Thing> __0, Pawn __1)
    {
        if (Multiplayer.Client != null && __0 != null && PlayerRelations.Player(__1.Faction))
            __0 = __0.OfType<Pawn>().Where(p => Captivity.CanTreat(p, __1.Faction)).OrderBy(p => p.thingIDNumber);
    }
}
