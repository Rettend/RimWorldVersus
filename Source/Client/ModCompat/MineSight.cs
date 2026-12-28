using System.Reflection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class MineSight
{
    private static Func<Designator, IEnumerable<IntVec3>, bool> gesture;
    private static FieldInfo components, cells;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "MineSight.";
        var plan = new ModPatches(assembly, typeof(MineSight));
        plan.Add(root + "MineSightOverlayState", "ExposeData", "Void()", prefix: nameof(SinglePlayer));
        plan.Add(root + "DesignateMultiCellPatch", "ShouldDesignateVein", "static Boolean(Designator,IEnumerable`1)",
            prefix: nameof(Input));
        gesture = (Func<Designator, IEnumerable<IntVec3>, bool>)plan.targets[^1].method
            .CreateDelegate(typeof(Func<Designator, IEnumerable<IntVec3>, bool>));
        plan.Native(typeof(DesignatorPatches), nameof(DesignatorPatches.DesignateMultiCell), prefix: nameof(Drag));
        plan.Add(root + "MineMarkerClickInputPatch", "ToggleMineVeinDesignation",
            "static Boolean(Map,MarkerMineVeinTarget,Boolean&)", prefix: nameof(Marker));
        components = AccessTools.Field(assembly.GetType(root + "MarkerMineVeinTarget", true), "Components");
        cells = AccessTools.Field(assembly.GetType(root + "MarkerMineVeinComponent", true), "Cells");
        if (components?.FieldType.FullName != root + "MarkerMineVeinComponent[]" || cells?.FieldType != typeof(IntVec3[]))
            throw new InvalidOperationException("Mine Sight marker cells changed");
        plan.sync = AccessTools.Method(typeof(MineSight), nameof(Order));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Input() => SinglePlayer() || Multiplayer.InInterface;

    private static bool Drag(Designator __0, IEnumerable<IntVec3> __1, ref bool __result)
    {
        if (!Multiplayer.InInterface || __0.GetType() != typeof(Designator_Mine) || !gesture(__0, __1)) return true;
        var cell = __1.First();
        var map = __0.Map;
        Order(map, [cell], Marked(map, cell), true);
        __result = false;
        return false;
    }

    private static bool Marker(Map __0, object __1, ref bool __2, ref bool __result)
    {
        if (SinglePlayer()) return true;
        __2 = __result = false;
        if (!Multiplayer.InInterface || components.GetValue(__1) is not Array parts) return false;
        var seeds = parts.Cast<object>().SelectMany(part => (IntVec3[])cells.GetValue(part))
            .Where(c => Valid(__0, c)).Distinct().ToArray();
        if (seeds.Length == 0) return false;
        Order(__0, seeds, seeds.All(c => Marked(__0, c)), false);
        __result = true;
        return false;
    }

    private static bool Marked(Map map, IntVec3 cell) =>
        map.designationManager.DesignationAt(cell, DesignationDefOf.MineVein) != null;

    private static bool Valid(Map map, IntVec3 cell) => cell.InBounds(map) && !cell.Fogged(map) &&
        cell.GetEdifice(map) is Mineable ore && ore.def.building?.veinMineable == true;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Order(Map map, IntVec3[] seeds, bool remove, bool contiguous)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || map?.MpComp() is not { } comp ||
            !comp.factionData.TryGetValue(actor.loadID, out var data) || data.designationManager != map.designationManager ||
            seeds == null || contiguous && seeds.Length != 1) return;
        bool added = false;
        foreach (var cell in seeds)
        {
            if (!Valid(map, cell) || Marked(map, cell) != remove) continue;
            var def = cell.GetEdifice(map).def;
            if (!remove)
            {
                Designator_MineVein.FloodFillDesignations(cell, map, def);
                added |= Marked(map, cell);
            }
            else if (contiguous) Designator_MineVein.RemoveContiguousDesignations(cell, map, def);
            else map.designationManager.TryRemoveDesignation(cell, DesignationDefOf.MineVein);
        }
        if (added && TickPatch.currentExecutingCmdIssuedBySelf)
            Designator_Mine.PossiblyWarnPlayerOnDesignatingMining();
    }
}
