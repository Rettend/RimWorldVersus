using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using RimWorld;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch]
static class BossCallerOrder
{
    internal static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(CallBossgroupUtility), nameof(CallBossgroupUtility.TryStartSummonBossgroupJob));
        yield return AccessTools.Method(typeof(ThoughtWorker_HateAura), nameof(ThoughtWorker_HateAura.CurrentStateInternal));
        yield return AccessTools.Method(typeof(JobGiver_OptimizeApparel), nameof(JobGiver_OptimizeApparel.TryCreateRecolorJob));
    }

    internal static List<Thing> Candidates(List<Thing> things) => Multiplayer.Client == null ? things : new(things);

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var lookup = AccessTools.Method(typeof(ListerThings), nameof(ListerThings.ThingsOfDef));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.Calls(lookup))
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(BossCallerOrder), nameof(Candidates)));
        }
    }
}
