using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class MeatPolicy : IExposable
{
    private static Func<MeatPolicy> host;
    private static string startup;
    private static string beforeIdeology;
    private string outputs;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(MeatPolicy));
        plan.Method("AlienMeatTest.Patch_ThingDefGenerator_Meat", "Postfix", "static IEnumerable`1(IEnumerable`1)");

        // Meat definitions are merged before save loading, so compare the actual outputs, not the options pending restart.
        var rules = Rules(DefDatabase<ThingDef>.AllDefs);
        MultiplayerData.localDefInfos["OptimizationMeats"] = MultiplayerData.GetDefInfo(rules, GenText.StableStringHash);
        startup = string.Join(";", rules);
        beforeIdeology = string.Join(";", Rules(WithoutDryads(DefDatabase<ThingDef>.AllDefs)));
        host = HostSettings.Register("mpMeatPolicy", () => new MeatPolicy { outputs = startup }, () => new MeatPolicy());
        return plan;
    }

    private static string[] Rules(IEnumerable<ThingDef> defs) => defs
        .Where(d => d.race?.meatDef != null)
        .Select(d => d.defName + "=" + d.race.meatDef.defName)
        .OrderBy(rule => rule, StringComparer.Ordinal).ToArray();

    private static IEnumerable<ThingDef> WithoutDryads(IEnumerable<ThingDef> defs) =>
        defs.Where(d => d.race?.Dryad != true);

    internal static bool MatchesSave() => host?.Invoke().outputs is not { } saved || saved == startup;

    public void ExposeData()
    {
        Scribe_Values.Look(ref outputs, "outputs");
        if (Scribe.mode == LoadSaveMode.LoadingVars && outputs != null && outputs == beforeIdeology)
            outputs = startup;
    }
}
