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
        var colonies = map.MpComp().factionData;
        int turn = (Find.TickManager.TicksGame + map.uniqueID) % 250, index = 0;

        // Creating an area allocates an ID. Only do it in a tick. Colonies take turns so no single tick is slow.
        foreach (var id in colonies.Keys)
        {
            if (index++ * 250 / colonies.Count != turn) continue;
            var faction = Find.FactionManager.GetById(id);
            if (!PlayerRelations.Player(faction)) continue;
            using var scope = new FactionMapScope(map, faction);
            reconcile.Invoke(__instance, null);
        }
        return false;
    }
}
