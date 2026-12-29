using System.Linq;
using System.Reflection;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Talking
{
    private static FieldInfo[] options;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = Plan(assembly);
        Compare();
        return plan;
    }

    private static ModPatches Plan(Assembly assembly)
    {
        const string settings = "TalkingIsntEverything.Settings";
        var plan = new ModPatches(assembly, typeof(Talking));
        options = assembly.GetType(settings, true).GetFields(BindingFlags.Static | BindingFlags.Public)
            .Where(f => f.FieldType.FullName == typeof(bool).FullName && f.Name.StartsWith("allow", System.StringComparison.Ordinal))
            .OrderBy(f => f.Name, System.StringComparer.Ordinal).ToArray();
        if (options.Length != 11) throw new System.InvalidOperationException("Unexpected talking settings");
        plan.Add(settings, "DoSettingsWindowContents", "static Void(Rect)", nameof(CanEdit));
        plan.Add(settings, "ApplySettings", "static Void()", postfix: nameof(Compare));
        return plan;
    }

    private static bool CanEdit() => Multiplayer.Client == null;

    // These options change interaction swaps, work capacities and stat factors before joining.
    private static void Compare() =>
        MultiplayerData.localDefInfos["TalkingIsntEverything"] = MultiplayerData.GetDefInfo(
            options.Select(f => f.Name + "=" + f.GetValue(null)), GenText.StableStringHash);
}
