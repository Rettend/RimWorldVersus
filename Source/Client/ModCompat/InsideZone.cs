using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class InsideZone
{
    private static MethodInfo reconcile;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(InsideZone));
        const string component = "InsideZone.MapComponent_InsideArea";
        reconcile = plan.Method(component, "Reconcile", "Void()");
        plan.Add(component, "FinalizeInit", "Void()", prefix: nameof(SinglePlayer));
        plan.Add(component, "MapComponentTick", "Void()", prefix: nameof(Update));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static bool Update(MapComponent __instance)
    {
        if (SinglePlayer()) return true;
        var map = __instance.map;
        if ((Find.TickManager.TicksGame + map.uniqueID) % 250 != 0) return false;

        // Creating an area allocates an ID. Only do it in a tick, in faction ID order.
        foreach (var id in map.MpComp().factionData.Keys)
        {
            var faction = Find.FactionManager.GetById(id);
            if (!PlayerRelations.Player(faction)) continue;
            using var scope = new FactionMapScope(map, faction);
            reconcile.Invoke(__instance, null);
        }
        return false;
    }
}
