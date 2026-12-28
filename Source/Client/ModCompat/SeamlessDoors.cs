using System.Reflection;

namespace Multiplayer.Client.ModCompat;

internal static class SeamlessDoors
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(SeamlessDoors));
        const string component = "SeamlessDoors.MapComponent_DoorFloor";
        plan.Add(component, "ManageProxyTerrain", "Void(HashSet`1)", prefix: nameof(SinglePlayer));
        plan.Add(component, "BuildDrawCallsForDoor", "Void(Building_Door)",
            reads: [plan.Filter("SeamlessDoors.SeamlessDoorsSettings", "autoProxy", 1, nameof(Proxy))]);
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Proxy(bool value) => SinglePlayer() && value;
}
