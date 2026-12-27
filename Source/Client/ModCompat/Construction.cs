using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Construction
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string Core = "SmarterConstruction.Core.";
        const string Patches = "SmarterConstruction.Patches.";
        var plan = new ModPatches(assembly, typeof(Construction));
        ModPatches.Read Cache(int count) =>
            plan.Filter("SmarterConstruction.SmarterConstructionSettings", "EnableCaching", count, nameof(CacheEnabled));

        plan.Add(Patches + "WorkGiver_ConstructFinishFrames_JobOnThing", "Postfix",
            "static Void(Pawn,Thing,Job&,Boolean,WorkGiver_ConstructFinishFrames)", prefix: nameof(CheckEnclosure));
        plan.Add(Patches + "Patch_WorkGiver_Scanner_GetPriority", "PriorityPostfix",
            "static Void(Pawn,TargetInfo,Single&,WorkGiver_Scanner)", reads: [Cache(2)]);
        plan.Add(Core + "EncloseThingsCache", "GetIfAvailable", "EncloseThingsResult(Thing,Int32)", reads: [Cache(1)]);
        plan.Add(Core + "EncloseThingsCache", "Add", "Void(Thing,EncloseThingsResult)", reads: [Cache(1)]);
        plan.Add(Core + "PawnPositionCache", "IsPawnStuck", "Boolean(Pawn)", postfix: nameof(Stuck), reads: [Cache(1)]);
        plan.Add(Core + "ClosedRegionDetector", "WouldEncloseThings", "static EncloseThingsResult(Thing,Pawn,Int32)",
            prefix: nameof(Enter), finalizer: nameof(Leave));
        plan.Add(Patches + "TranspilerHelper", "EndJobIfEnclosing", "static Boolean(Frame,Pawn)",
            prefix: nameof(Enter), finalizer: nameof(Leave));
        plan.Add(Core + "ClosedRegionDetector", "FloodFill", "static HashSet`1(IWalkabilityHandler,IntVec3,HashSet`1)", prefix: nameof(Fill));
        plan.Add(Core + "WalkabilityHandler", "Walkable", "Boolean(IntVec3)", postfix: nameof(Door));
        return plan;
    }

    private static bool CheckEnclosure() => Multiplayer.Client == null || !Multiplayer.InInterface;

    private static bool CacheEnabled(bool enabled) => enabled && Multiplayer.Client == null;

    private static void Stuck(Pawn __0, ref bool __result)
    {
        if (Multiplayer.Client == null || __0?.CurJob is not { startTick: >= 0 } job || __0.pather == null) return;
        __result = Find.TickManager.TicksGame - job.startTick >= 300 && !__0.pather.ChangedCellRecently(299);
    }

    [ThreadStatic] private static Pawn builder;

    [ThreadStatic] private static HashSet<IntVec3> spare;
    [ThreadStatic] private static HashSet<IntVec3> visited;

    private static void Enter(Pawn __1, out (Pawn pawn, HashSet<IntVec3> cells) __state)
    {
        __state = (builder, visited);
        if (Multiplayer.Client == null) return;
        builder = __1;
        visited = spare;
        spare = null;
    }

    private static void Leave((Pawn pawn, HashSet<IntVec3> cells) __state)
    {
        if (visited != null && visited != __state.cells)
        {
            visited.Clear();
            spare = visited;
        }
        (builder, visited) = __state;
    }

    // The detector consumes each result before starting the next fill and copies small regions into its own set.
    private static bool Fill(object __0, IntVec3 __1, HashSet<IntVec3> __2, ref HashSet<IntVec3> __result)
    {
        if (builder == null || __0 is not MapComponent handler || Multiplayer.InInterface) return true;
        var map = handler.map;
        var grid = map.pathing.Normal.pathGrid;
        bool Open(IntVec3 cell) => grid.Walkable(cell) &&
            (cell.GetEdifice(map) is not Building_Door door || door.CanPhysicallyPass(builder));

        var cells = visited ??= new HashSet<IntVec3>(100);
        cells.Clear();
        __result = cells;
        if (!Open(__1))
        {
            foreach (var direction in GenAdj.CardinalDirections)
                if (!__2.Contains(__1 + direction) && Open(__1 + direction)) return false;
            cells.Add(__1);
            return false;
        }

        // Match the mod's 100-cell limit and west, south, east, north traversal.
        Span<IntVec3> queue = stackalloc IntVec3[1 + 4 * 100];
        queue[0] = __1;
        for (int i = 0, end = 1; i < end && cells.Count < 100; i++)
        {
            var cell = queue[i];
            if (cells.Contains(cell) || __2.Contains(cell) || !Open(cell)) continue;
            cells.Add(cell);
            for (int d = 3; d >= 0; d--) queue[end++] = cell + GenAdj.CardinalDirections[d];
        }
        return false;
    }

    private static void Door(MapComponent __instance, IntVec3 __0, ref bool __result)
    {
        if (__result && builder != null && __0.GetEdifice(__instance.map) is Building_Door door)
            __result = door.CanPhysicallyPass(builder);
    }
}