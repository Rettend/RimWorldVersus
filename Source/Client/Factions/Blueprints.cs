using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Verse;

namespace Multiplayer.Client
{
    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.CanPlaceBlueprintAt_NewTemp))]
    static class CanPlaceBlueprintAtPatch
    {
        public static readonly MethodInfo HiddenPlanMethod = AccessTools.Method(typeof(CanPlaceBlueprintAtPatch), nameof(HiddenPlan));
        public static readonly MethodInfo PreservePlanMethod = AccessTools.Method(typeof(CanPlaceBlueprintAtPatch), nameof(PreservePlan));

        // The native predicate covers both the identical-plan check and the full rotated footprint.
        static bool Prefix(BuildableDef entDef, IntVec3 center, Map map, ref AcceptanceReport __result,
            ref Predicate<Thing> skipBlockingThing)
        {
            if (Multiplayer.Client == null) return true;
            if (ProtectedFrame(entDef, center, map))
            {
                __result = "SpaceAlreadyOccupied".Translate();
                return false;
            }
            if (skipBlockingThing == null) skipBlockingThing = HiddenPlan;
            else skipBlockingThing = Combine(skipBlockingThing);
            return true;
        }

        // Designator_Build directly destroys every matching frame at the center before placing.
        internal static bool ProtectedFrame(BuildableDef def, IntVec3 cell, Map map)
        {
            if (!PlayerRelations.Active || def.blueprintDef?.replaceTags == null || !cell.InBounds(map)) return false;
            foreach (var thing in cell.GetThingList(map))
                if (thing is Frame frame && GenConstruct.HasMatchingReplacementTag(def.blueprintDef, frame.def) &&
                    ColonyProperty.BuildingProtected(frame, Faction.OfPlayer)) return true;
            return false;
        }

        static Predicate<Thing> Combine(Predicate<Thing> skip) => thing => HiddenPlan(thing) || skip(thing);

        internal static bool HiddenPlan(Thing oldThing) => oldThing.def.IsBlueprint && Multiplayer.Client != null &&
            Hidden(oldThing.Faction, Faction.OfPlayer);

        static bool Hidden(Faction owner, Faction actor, bool loading = false) =>
            ColonyViewRules.IgnoreBlueprint(owner == actor, !loading && PlayerRelations.Allied(actor, owner), loading);

        static bool PreservePlan(BuildableDef newThing, Thing oldThing)
        {
            // A frame is solid even though a floor frame also reports IsBlueprint.
            if (newThing is not ThingDef { IsBlueprint: true, IsFrame: false } || !oldThing.def.IsBlueprint ||
                Multiplayer.Client == null) return false;
            var (plan, loading) = SpawningBlueprint.current;
            if (plan == null || plan.def != newThing) return HiddenPlan(oldThing);
            return Hidden(oldThing.Faction, plan.Faction, loading);
        }
    }

    [HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.DesignateSingleCell))]
    static class ProtectFrameReplacement
    {
        static bool Prefix(Designator_Build __instance, IntVec3 c) => __instance.eyedropMode ||
            !CanPlaceBlueprintAtPatch.ProtectedFrame(__instance.entDef, c, __instance.Map);
    }

    // Explicit wipes run under the designator's faction. Spawn can run under a worker or during load.
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn), typeof(Thing), typeof(IntVec3), typeof(Map),
        typeof(Rot4), typeof(WipeMode), typeof(bool), typeof(bool))]
    static class SpawningBlueprint
    {
        [ThreadStatic] internal static (Blueprint plan, bool loading) current;

        static void Prefix(Thing newThing, bool respawningAfterLoad, out (Blueprint, bool) __state)
        {
            __state = current;
            current = (newThing as Blueprint, respawningAfterLoad);
        }

        static void Finalizer((Blueprint, bool) __state) => current = __state;
    }

    // Interaction cells and place workers read the grid separately from the main placement predicate.
    [HarmonyPatch]
    static class PlacementThings
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GenConstruct), nameof(GenConstruct.CanBuildOnTerrain));
            yield return AccessTools.Method(typeof(GenConstruct), nameof(GenConstruct.InteractionCellStandable));
            yield return AccessTools.Method(typeof(GenConstruct), nameof(GenConstruct.NotBlockingAnyInteractionCells));
            yield return AccessTools.Method(typeof(Designator_Build), nameof(Designator.DesignateSingleCell));
            yield return AccessTools.Method(typeof(PlaceWorker_DoorLearnOpeningSpeed), nameof(PlaceWorker.PostPlace));
            yield return AccessTools.Method(typeof(PlaceWorker_WatermillGenerator), nameof(PlaceWorker.DrawGhost));
            foreach (var type in new[] { typeof(PlaceWorker_NeverAdjacentTrap), typeof(PlaceWorker_NeverAdjacentSameDef),
                         typeof(PlaceWorker_PreventInteractionSpotOverlap), typeof(PlaceWorker_Conduit),
                         typeof(PlaceWorker_BandNode), typeof(PlaceWorker_NextToHopperAccepter),
                         typeof(PlaceWorker_BuildingsValidOverSubstructure), typeof(PlaceWorker_InvalidOverSubstructure),
                         typeof(PlaceWorker_Cooler) })
                yield return AccessTools.DeclaredMethod(type, nameof(PlaceWorker.AllowsPlacing));
        }

        internal static List<Thing> Visible(List<Thing> things)
        {
            if (Multiplayer.Client == null) return things;
            for (int i = 0; i < things.Count; ++i)
                if (CanPlaceBlueprintAtPatch.HiddenPlan(things[i]))
                    return things.FindAll(t => !CanPlaceBlueprintAtPatch.HiddenPlan(t));
            return things;
        }

        static T First<T>(IntVec3 cell, Map map) where T : Thing
        {
            foreach (var thing in cell.GetThingList(map))
                if (thing is T match && !CanPlaceBlueprintAtPatch.HiddenPlan(match)) return match;
            return null;
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var visible = AccessTools.Method(typeof(PlacementThings), nameof(Visible));
            foreach (var instruction in instructions)
            {
                if (instruction.operand is MethodInfo { Name: nameof(GridsUtility.GetFirstThing), IsGenericMethod: true } first &&
                    first.DeclaringType == typeof(GridsUtility))
                    instruction.operand = AccessTools.Method(typeof(PlacementThings), nameof(First)).MakeGenericMethod(first.GetGenericArguments());
                yield return instruction;
                if (instruction.operand is MethodInfo read && read.ReturnType == typeof(List<Thing>) &&
                    (read.DeclaringType == typeof(ThingGrid) || read.DeclaringType == typeof(GridsUtility) ||
                     read.DeclaringType == typeof(ListerThings)))
                    yield return new CodeInstruction(OpCodes.Call, visible);
            }
        }
    }

    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.WipeExistingThings))]
    static class WipeExistingThingsPatch
    {
        static MethodInfo SpawningWipes = AccessTools.Method(typeof(GenSpawn), nameof(GenSpawn.SpawningWipes));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> insts)
        {
            foreach (CodeInstruction inst in insts)
            {
                yield return inst;

                if (inst.opcode == OpCodes.Call && inst.operand as MethodInfo == SpawningWipes)
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldloc_3);
                    yield return new CodeInstruction(OpCodes.Call, CanPlaceBlueprintAtPatch.PreservePlanMethod);
                    yield return new CodeInstruction(OpCodes.Not);
                    yield return new CodeInstruction(OpCodes.And);
                }
            }
        }
    }

    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.WipeAndRefundExistingThings))]
    static class WipeAndRefundExistingThingsPatch
    {
        static MethodInfo SpawningWipes = AccessTools.Method(typeof(GenSpawn), nameof(GenSpawn.SpawningWipes));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> insts)
        {
            foreach (CodeInstruction inst in insts)
            {
                yield return inst;

                if (inst.opcode == OpCodes.Call && inst.operand as MethodInfo == SpawningWipes)
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_2);
                    yield return new CodeInstruction(OpCodes.Ldloc_S, 4);
                    yield return new CodeInstruction(OpCodes.Call, CanPlaceBlueprintAtPatch.PreservePlanMethod);
                    yield return new CodeInstruction(OpCodes.Not);
                    yield return new CodeInstruction(OpCodes.And);
                }
            }
        }
    }

    [HarmonyPatch(typeof(GenPlace), nameof(GenPlace.HaulPlaceBlockerIn))]
    static class HaulPlaceBlockerInPatch
    {
        static IEnumerable<CodeInstruction> Transpiler(ILGenerator gen, IEnumerable<CodeInstruction> e, MethodBase original)
        {
            List<CodeInstruction> insts = e.ToList();
            Label label = gen.DefineLabel();

            CodeFinder finder = new CodeFinder(original, insts);
            int pos = finder.Forward(OpCodes.Stloc_2);

            insts.Insert(
                pos + 1,
                new CodeInstruction(OpCodes.Ldloc_2),
                new CodeInstruction(OpCodes.Call, CanPlaceBlueprintAtPatch.HiddenPlanMethod),
                new CodeInstruction(OpCodes.Brtrue, label)
            );

            int ret = finder.End().Advance(-1).Backward(OpCodes.Ret);
            insts[ret + 1].labels.Add(label);

            return insts;
        }
    }

    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.SpawningWipes))]
    static class SpawningWipesBlueprintPatch
    {
        static void Postfix(ref bool __result, BuildableDef newEntDef, BuildableDef oldEntDef)
        {
            ThingDef newDef = newEntDef as ThingDef;
            ThingDef oldDef = oldEntDef as ThingDef;
            if (newDef == null || oldDef == null) return;

            if (__result || !oldDef.IsBlueprint || newDef.IsBlueprint && !newDef.IsFrame) return;
            // Map.FinalizeLoading restores plans before the buildings they are meant to replace.
            if (SpawningBlueprint.current.loading) return;

            // Older saves can have conflicting plans. A completed replacement must also clear the old plan.
            var built = GenConstruct.BuiltDefOf(newDef);
            var planned = GenConstruct.BuiltDefOf(oldDef);
            __result = planned == built || !GenConstruct.CanPlaceBlueprintOver(planned, newDef) ||
                built.blueprintDef is { IsBlueprint: true, IsFrame: false } replacement &&
                GenSpawn.SpawningWipes(replacement, oldDef);
        }
    }

    // Keep the shared link grid complete. Filter blueprint links while printing,
    // using the blueprint's owner rather than the local client's faction.
    [HarmonyPatch]
    static class LinkGridBlueprintPatch
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Graphic_Linked), nameof(Graphic_Linked.ShouldLinkWith));
            yield return AccessTools.DeclaredMethod(typeof(Graphic_LinkedAsymmetric), nameof(Graphic_Linked.ShouldLinkWith));
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var linkFlagsAt = AccessTools.Method(typeof(LinkGrid), nameof(LinkGrid.LinkFlagsAt));
            var blueprintLinkFlagsAt = AccessTools.Method(typeof(LinkGridBlueprintPatch), nameof(BlueprintLinkFlagsAt));

            foreach (var instruction in instructions)
            {
                if (instruction.Calls(linkFlagsAt))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Call, blueprintLinkFlagsAt);
                }
                else
                    yield return instruction;
            }
        }

        static LinkFlags BlueprintLinkFlagsAt(LinkGrid grid, IntVec3 cell, Thing parent)
        {
            if (Multiplayer.Client == null || !parent.def.IsBlueprint)
                return grid.LinkFlagsAt(cell);

            LinkFlags flags = LinkFlags.None;
            foreach (var thing in cell.GetThingList(parent.Map))
                if (thing.def.graphicData != null && (!thing.def.IsBlueprint || thing.Faction == parent.Faction))
                    flags |= thing.def.graphicData.linkFlags;
            return flags;
        }
    }

    // todo revisit for pvp
    //[HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.DesignateSingleCell))]
    static class DisableInstaBuild
    {
        static MethodInfo GetStatValueAbstract = AccessTools.Method(typeof(StatExtension), nameof(StatExtension.GetStatValueAbstract), new []{ typeof(BuildableDef), typeof(StatDef), typeof(ThingDef) });
        static MethodInfo WorkToBuildMethod = AccessTools.Method(typeof(DisableInstaBuild), nameof(WorkToBuild));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> e, MethodBase original)
        {
            List<CodeInstruction> insts = e.ToList();
            int pos = new CodeFinder(original, insts).Forward(OpCodes.Call, GetStatValueAbstract);
            insts[pos + 1] = new CodeInstruction(OpCodes.Call, WorkToBuildMethod);

            return insts;
        }

        static float WorkToBuild() => Multiplayer.Client == null ? 0f : -1f;
    }

    [HarmonyPatch(typeof(Frame), nameof(Frame.FailConstruction))]
    static class KeepFailedFrameGlow
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool found = false;
            foreach (var code in instructions)
            {
                yield return code;
                if (code.opcode != OpCodes.Castclass || !Equals(code.operand, typeof(Blueprint_Build))) continue;
                found = true;
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.LoadField(typeof(Frame), nameof(Frame.glowerColorOverride));
                yield return CodeInstruction.StoreField(typeof(Blueprint_Build), nameof(Blueprint_Build.glowerColorOverride));
            }
            if (!found) throw new InvalidOperationException("Missing replacement blueprint in Frame.FailConstruction");
        }
    }

    [HarmonyPatch(typeof(Frame), nameof(Frame.WorkToBuild), MethodType.Getter)]
    static class NoZeroWorkFrames
    {
        static void Postfix(ref float __result)
        {
            __result = Math.Max(5, __result); // >=5 otherwise the game complains about jobs starting too fast
        }
    }

    [HarmonyPatch(typeof(WorkGiver_ConstructDeliverResourcesToBlueprints), nameof(WorkGiver_ConstructDeliverResourcesToBlueprints.NoCostFrameMakeJobFor))]
    static class OnlyConstructorsPlaceNoCostFrames
    {
        static MethodInfo IsConstructionMethod = AccessTools.Method(typeof(OnlyConstructorsPlaceNoCostFrames), nameof(IsConstruction));

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> insts)
        {
            foreach (CodeInstruction inst in insts)
            {
                yield return inst;

                if (inst.opcode == OpCodes.Isinst && inst.operand as Type == typeof(Blueprint))
                {
                    yield return new CodeInstruction(OpCodes.Ldnull);
                    yield return new CodeInstruction(OpCodes.Cgt_Un);

                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, IsConstructionMethod);

                    yield return new CodeInstruction(OpCodes.And);
                }
            }
        }

        static bool IsConstruction(WorkGiver w) => w.def.workType == WorkTypeDefOf.Construction;
    }

}
