using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class SortedCategories
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "DavaiSortedCategories.";
        var plan = new ModPatches(assembly, typeof(SortedCategories));
        plan.Method(root + "Startup", "SortDrugs", "static Void(ModSettings)");
        plan.Method(root + "Startup", "SortMilk", "static Void(ModSettings)");
        var settings = assembly.GetType(root + "Mod", true).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetValue(null) ?? throw new MissingFieldException(root + "Mod", "_settings");

        // Sorting has already run, including label-based matches. Compare the resulting definitions at join.
        var values = new List<string>();
        foreach (var field in settings.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            var value = field.GetValue(settings);
            values.Add(field.Name + "=" + (value is List<string> list ? string.Join(",", list) : value));
        }
        foreach (var def in DefDatabase<ThingDef>.AllDefsListForReading)
            if (def.thingCategories != null)
                values.Add(def.defName + ":" + string.Join(",", def.thingCategories.Select(c => c.defName)));
        foreach (var category in DefDatabase<ThingCategoryDef>.AllDefsListForReading)
            values.Add(category.defName + ":" + category.parent?.defName);
        MultiplayerData.localDefInfos["DavaiSortedCategories"] = MultiplayerData.GetDefInfo(values, GenText.StableStringHash);
        return plan;
    }
}
