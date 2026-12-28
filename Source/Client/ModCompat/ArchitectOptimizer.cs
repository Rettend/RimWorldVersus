using System.Reflection;

namespace Multiplayer.Client.ModCompat;

internal static class ArchitectOptimizer
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(ArchitectOptimizer));
        const string cache = "ArchitectMenuOptimizer.StuffDefCache";
        plan.Add(cache, "TryGet", "static Boolean(Designator_Build,ThingDef&)", prefix: nameof(SinglePlayer));
        plan.Add(cache, "Store", "static Void(Designator_Build,ThingDef)", prefix: nameof(SinglePlayer));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
}
