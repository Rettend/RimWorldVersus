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

internal static partial class QualityBuilder
{
    private static Type component, skilled, unskilled;
    private static FieldInfo choice;
    private static PropertyInfo reached, pending, attempts, desired, enabled;
    private static Action<Thing, QualityCategory?, bool> apply;
    private static Func<Map, int> best;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "QualityBuilder.";
        const string utility = root + "QualityBuilder";
        const string settings = root + "QualityBuilderModSettings";
        const string work = root + "_WorkGiver_ConstructFinishFrames";
        var plan = new ModPatches(assembly, typeof(QualityBuilder));
        component = assembly.GetType(root + "CompQualityBuilder", true);
        PropertyInfo Property(string name, Type type) => component.GetProperty(name) is { CanRead: true, CanWrite: true } p &&
            p.PropertyType == type ? p : throw new MissingMemberException(component.FullName, name);
        reached = Property("isDesiredMinQualityReached", typeof(bool));
        pending = Property("pendingQualityRebuild", typeof(bool));
        attempts = Property("qualityRebuildAttempts", typeof(int));
        desired = Property("desiredMinQuality", typeof(QualityCategory));
        enabled = Property("isSkilled", typeof(bool));
        plan.Add(utility, "GetFirstBuildingBuildingOrFrame", "static Thing(Map,IntVec3)", prefix: nameof(FirstEditable));
        plan.Add(utility, "checkAndDesignateForRebuild", "static Void(Building,CompQualityBuilder)", prefix: nameof(CheckQuality));
        plan.Native(typeof(DesignationManager), nameof(DesignationManager.RemoveDesignation), postfix: nameof(Cancelled));
        skilled = assembly.GetType(root + "_Designator_SkilledBuilder", true);
        unskilled = assembly.GetType(root + "_Designator_UnSkilledBuilder", true);
        choice = AccessTools.Field(skilled, "curQualityCat");
        if (choice?.FieldType != typeof(QualityCategory?)) throw new MissingFieldException(skilled.FullName, "curQualityCat");

        PrepareSettings(plan, assembly);
        plan.Add(settings, "getSettings", "static QualityBuilderModSettings(Map)", prefix: nameof(Settings));
        plan.Add(root + "QualityBuilder_MapComponent", "ExposeData", "Void()", prefix: nameof(SinglePlayer));
        best = (Func<Map, int>)plan.Method(utility, "getBestConstructorSkill", "static Int32(Map)").CreateDelegate(typeof(Func<Map, int>));
        plan.Add(settings, "getBestConstructionSkillCached", "Int32(Map)", prefix: nameof(Best));
        plan.Add(work, "Postfix", "static Void(Job&,Pawn,Thing,Boolean)", prefix: nameof(Worker), finalizer: nameof(End));
        plan.Add(work, "kickUnqualifiedBuilders", "static Void(Thing,Pawn)", prefix: nameof(SinglePlayer));

        plan.Add(utility, "setSkilled", "static Void(Thing,Nullable`1,Boolean)", prefix: nameof(Change), finalizer: nameof(End));
        apply = (Action<Thing, QualityCategory?, bool>)plan.targets[^1].method.CreateDelegate(typeof(Action<Thing, QualityCategory?, bool>));
        plan.Add(component.FullName, "PostSpawnSetup", "Void(Boolean)", prefix: nameof(Spawn), finalizer: nameof(End));
        plan.Add(root + "_JobDriver_ConstructFinishFrame", "afterFinishToil", "static Void(CompQualityBuilder,Map,LocalTargetInfo)",
            prefix: nameof(Finish), finalizer: nameof(End));
        plan.Add(root + "_JobDriver_Deconstruct_FinishedRemoving", "Postfix", "static Void(JobDriver_Deconstruct)",
            prefix: nameof(Rebuild), finalizer: nameof(End));
        plan.Native(typeof(DesignatorPatches), nameof(DesignatorPatches.DesignateMultiCell), prefix: nameof(Drag));
        plan.Native(typeof(DesignatorPatches), nameof(DesignatorPatches.DesignateSingleCell), prefix: nameof(Cell));
        plan.Native(typeof(DesignatorPatches), nameof(DesignatorPatches.DesignateThing), prefix: nameof(Target));
        foreach (var tool in new[] { skilled, unskilled })
        {
            plan.Add(tool.FullName, "DesignateThing", "Void(Thing)", prefix: nameof(SinglePlayer));
            plan.Add(tool.FullName, "DesignateSingleCell", "Void(IntVec3)", prefix: nameof(SinglePlayer));
        }
        plan.sync = AccessTools.Method(typeof(QualityBuilder), nameof(Set));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static bool FirstEditable(Map __0, IntVec3 __1, ref Thing __result)
    {
        if (!Multiplayer.InInterface) return true;
        foreach (var target in __0.thingGrid.ThingsListAt(__1))
            if (target is Blueprint or Frame && Eligible(target) && BuildingAccess.Editable(target, Faction.OfPlayer))
            {
                __result = target;
                break;
            }
        return false;
    }

    private static bool Best(Map __0, ref int __result)
    {
        if (SinglePlayer()) return true;
        __result = best(__0);
        return false;
    }

    private static bool Scope(Thing thing, out FactionMapScope __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        return thing?.Spawned == true && OwnerScope(thing.Map, thing.Faction, out __state);
    }

    private static void End(FactionMapScope __state) => __state?.Dispose();

    private static bool Worker(Pawn __1, Thing __2, out FactionMapScope __state)
    {
        __state = null;
        return SinglePlayer() || BuildingAccess.Editable(__2, __1.Faction) && Scope(__1, out __state);
    }

    private static bool Spawn(ThingComp __instance, bool __0, out FactionMapScope __state)
    {
        __state = null;
        // The saved comp and designation manager already contain the order on reload.
        return SinglePlayer() || !__0 && __instance.parent is Blueprint && Scope(__instance.parent, out __state);
    }

    private static void CheckQuality(Building __0, ThingComp __1)
    {
        if (SinglePlayer() || __0?.Spawned != true || __1 == null || !__0.TryGetQuality(out var actual)) return;
        var orders = __0.Map.designationManager;
        if (!PlayerRelations.Player(__0.Faction) || __0.Faction != Faction.OfPlayer) return;
        bool needsWork = (bool)enabled.GetValue(__1) && actual < (QualityCategory)desired.GetValue(__1);
        reached.SetValue(__1, !needsWork);
        if (!(bool)pending.GetValue(__1)) return;
        var order = orders.DesignationOn(__0, DesignationDefOf.Deconstruct);
        if (order == null) ResetPending(__1);
        else if (!needsWork) orders.RemoveDesignation(order);
    }

    private static void Cancelled(DesignationManager __instance, Designation __0)
    {
        if (SinglePlayer() || !Multiplayer.ExecutingCmds || __0.def != DesignationDefOf.Deconstruct ||
            __0.target.Thing is not Building { Spawned: true } building ||
            !BuildingAccess.Editable(building, TickPatch.currentExecutingCmdFaction) || building.Map.designationManager != __instance) return;
        var comp = building.AllComps.FirstOrDefault(component.IsInstanceOfType);
        if (comp != null && (bool)pending.GetValue(comp)) ResetPending(comp);
    }

    private static void ResetPending(ThingComp comp)
    {
        pending.SetValue(comp, false);
        attempts.SetValue(comp, 0);
    }

    private static bool Rebuild(JobDriver_Deconstruct __0, out FactionMapScope __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        var worker = __0.pawn;
        var target = __0.job.targetA.Thing;
        if (target == null || !BuildingAccess.Editable(target, worker.Faction)) return false;
        return OwnerScope(worker.Map, target.Faction, out __state);
    }

    private static bool Finish(ThingComp __0, Map __1, LocalTargetInfo __2, out FactionMapScope __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        if (__0?.parent is not Frame frame || __1 == null || !__2.Cell.InBounds(__1)) return false;
        foreach (var target in __2.Cell.GetThingList(__1))
            if (Eligible(target) && (target is Blueprint or Frame || target.def == frame.def.entityDefToBuild) &&
                target.Faction != frame.Faction) return false;
        return OwnerScope(__1, frame.Faction, out __state);
    }

    private static bool OwnerScope(Map map, Faction owner, out FactionMapScope scope)
    {
        scope = null;
        if (!PlayerRelations.Player(owner) || map?.MpComp()?.factionData.ContainsKey(owner.loadID) != true) return false;
        scope = new FactionMapScope(map, owner);
        return true;
    }

    private static bool Eligible(Thing thing) => thing is ThingWithComps { Spawned: true } parent &&
        parent.AllComps.Any(component.IsInstanceOfType);

    private static bool Change(Thing __0, QualityCategory? __1, bool __2, out FactionMapScope __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        if (!Eligible(__0)) return false;
        if (Multiplayer.InInterface)
        {
            if (BuildingAccess.Editable(__0, Multiplayer.RealPlayerFaction)) Set(__0, __1 ?? QualityCategory.Awful, __2);
            return false;
        }
        if (Multiplayer.ExecutingCmds && !BuildingAccess.Editable(__0, TickPatch.currentExecutingCmdFaction)) return false;
        return Scope(__0, out __state);
    }

    // The designator's right-click quality lives only on the originating client.
    private static bool Tool(Designator designator) => Multiplayer.InInterface &&
        (designator.GetType() == skilled || designator.GetType() == unskilled);

    private static bool Drag(Designator __0, IEnumerable<IntVec3> __1, ref bool __result)
    {
        if (!Tool(__0)) return true;
        foreach (var cell in __1) Cell(__0, cell, ref __result);
        __result = false;
        return false;
    }

    private static bool Cell(Designator __0, IntVec3 __1, ref bool __result)
    {
        if (!Tool(__0)) return true;
        if (__1.InBounds(__0.Map) && !__1.Fogged(__0.Map))
            foreach (var thing in __1.GetThingList(__0.Map))
                if (thing is Blueprint or Frame && BuildingAccess.Editable(thing, Multiplayer.RealPlayerFaction) && Eligible(thing))
                {
                    Target(__0, thing, ref __result);
                    break;
                }
        __result = false;
        return false;
    }

    private static bool Target(Designator __0, Thing __1, ref bool __result)
    {
        if (!Tool(__0)) return true;
        bool enable = __0.GetType() == skilled;
        if (__1 is Blueprint or Frame && Eligible(__1) && BuildingAccess.Editable(__1, Multiplayer.RealPlayerFaction) && __0.CanDesignateThing(__1))
            Set(__1, enable ? (QualityCategory?)choice.GetValue(__0) ?? Minimum(__1.Map) : QualityCategory.Awful, enable);
        __result = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Set(Thing target, QualityCategory quality, bool enable)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || !Eligible(target) || !BuildingAccess.Editable(target, actor) || target.Fogged() ||
            quality > QualityCategory.Legendary) return;
        apply(target, quality, enable);
        if (!enable) ResetPending(((ThingWithComps)target).AllComps.First(component.IsInstanceOfType));
    }
}
