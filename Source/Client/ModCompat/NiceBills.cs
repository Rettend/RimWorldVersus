using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Linq;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class NiceBills
{
    private static FieldInfo table, recipe, material, style, refresh;
    private static MethodInfo dropIndex;
    private static FieldInfo lastTable, naming;
    private static MethodInfo selectBill, rename, isMech, scroll;
    private static System.WeakReference<Bill> pendingSelection;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(NiceBills));
        const string drawer = "NiceBillTab.TabBillsDrawer";
        const string utils = "NiceBillTab.Utils";
        var selection = assembly.GetType("NiceBillTab.RecipeSelection", true);
        FieldInfo Field(string name) => selection.GetField(name) ?? throw new MissingFieldException(name);
        table = Field("workTable");
        recipe = Field("SelectedRecipe");
        material = Field("material");
        style = Field("style");
        refresh = AccessTools.Field(assembly.GetType(drawer, true), "shouldRefreshFilter") ?? throw new MissingFieldException(drawer);
        plan.Add(drawer, "TryAddBillToQueue", "static Boolean(RecipeSelection)", nameof(Create));
        plan.Add(utils, "TryAddBillToQueue", "static Void(ThingWithComps,RecipeDef,Int32,Map)", nameof(Craft));
        plan.Add(drawer, "SetMaterialToBill", "static Void(RecipeSelection,RecipeDef,Bill)", nameof(Material));
        plan.Add(drawer, "InsertBill", "static Void(Building_WorkTable,Bill,Int32)", nameof(Insert));
        plan.Add(drawer, "SuspendBill", "static Void(Bill,Boolean)", nameof(Suspend));
        plan.Add(drawer, "PlusAction", "static Void(Bill_Production,RecipeDef)", nameof(Plus));
        plan.Add(drawer, "MinusAction", "static Void(Bill_Production,RecipeDef)", nameof(Minus));
        plan.Add(drawer, "HandleBillDrop", "static Void(List`1,Vector2,Single)", nameof(Drop));
        dropIndex = plan.Method(drawer, "GetDropIndex", "static Int32(List`1,Vector2,Single)");
        plan.Add("NiceBillTab.ITab_Bills_FillTab_Patch", "Prefix", "static Boolean(ITab_Bills)", nameof(Begin),
            postfix: nameof(SelectPending), finalizer: nameof(End));
        plan.Add("NiceBillTab.StatMechanoidWorker", "GetMechStats", "static MechStats(ThingDef,ThingDef)", nameof(Preview));
        lastTable = assembly.GetType(drawer, true).GetField("LastSelTable") ?? throw new MissingFieldException("LastSelTable");
        naming = assembly.GetType("NiceBillTab.Settings", true).GetField("EnableAutoNaming") ?? throw new MissingFieldException("EnableAutoNaming");
        selectBill = plan.Method(drawer, "SelectBill", "static Void(Bill,Boolean)");
        scroll = plan.Method(drawer, "DoAutomaticScrollDecision", "static Void(Boolean)");
        rename = plan.Method(drawer, "AutoRenameBill", "static Void(Bill)");
        isMech = plan.Method("NiceBillTab.StatRequestWorker", "IsCraftableMechanoid", "static Boolean(ThingDef)");
        plan.Add("NiceBillTab.RecipeSelection", "RefreshStatCache", "Void(ThingDef)", change: il =>
            ModPatches.Replace(il, OpCodes.Call, "NiceBillTab.StatRequestWorker.IsCraftableMechanoid", 1,
                HarmonyLib.AccessTools.Method(typeof(NiceBills), nameof(PreviewAmmo))));
        plan.Add(utils, "FindClosestOnMap", "static Thing(ThingDef)", nameof(Closest));
        plan.Add(utils, "FindClosestOnMap", "static Thing(ThingDef,IntVec3)", nameof(ClosestAt));
        return plan;
    }

    private static bool Preview() => Multiplayer.Client == null;

    private static bool PreviewAmmo(ThingDef def) => Multiplayer.Client == null && (bool)isMech.Invoke(null, [def]);

    private static bool Closest(ThingDef __0, ref Thing __result) =>
        ClosestAt(__0, (lastTable.GetValue(null) as Building_WorkTable)?.Position ?? IntVec3.Invalid, ref __result);

    private static bool ClosestAt(ThingDef __0, IntVec3 __1, ref Thing __result)
    {
        if (Multiplayer.Client == null || __0.thingClass == null || !typeof(Building_WorkTable).IsAssignableFrom(__0.thingClass)) return true;
        if (lastTable.GetValue(null) is Building_WorkTable { Spawned: true } table)
            __result = GenClosest.ClosestThing_Global(__1, table.Map.listerThings.ThingsOfDef(__0), 9999f,
                t => Own(t as Building_WorkTable, Multiplayer.RealPlayerFaction));
        return false;
    }

    private static bool Warn(Building_WorkTable bench, RecipeDef def)
    {
        var pawns = bench.Map.mapPawns.FreeColonists.Where(p => p.Faction == bench.Faction || PlayerRelations.Allied(bench.Faction, p.Faction));
        if (ModsConfig.BiotechActive && def.mechanitorOnlyRecipe && !pawns.Any(MechanitorUtility.IsMechanitor))
            Find.WindowStack.Add(new Dialog_MessageBox("RecipeRequiresMechanitor".Translate(def.LabelCap)));
        else if (!pawns.Any(p => def.PawnSatisfiesSkillRequirements(p))) Bill.CreateNoPawnsWithSkillDialog(def);
        else return false;
        return true;
    }

    internal static void Begin(ref bool __state)
    {
        if (Multiplayer.Client == null) return;
        Rand.PushState();
        __state = true;
    }

    internal static void End(bool __state)
    {
        if (__state) Rand.PopState();
    }

    internal static bool Own(Building_WorkTable bench, Faction actor) =>
        BuildingAccess.Bills(bench, actor);

    internal static bool CanAdd(Building_WorkTable bench, RecipeDef def, Faction actor) =>
        Own(bench, actor) && bench.BillStack.Count < BillStack.MaxCount && def != null &&
        bench.def.AllRecipes.Contains(def) && def.AvailableNow && def.AvailableOnNow(bench);

    private static bool Create(object __0, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        if (__0 == null || !Multiplayer.ShouldSync) return false;
        var bench = (Building_WorkTable)table.GetValue(__0);
        var def = (RecipeDef)recipe.GetValue(__0);
        if (!CanAdd(bench, def, Multiplayer.RealPlayerFaction)) return false;
        Warn(bench, def);
        var bill = def.MakeNewBill((Precept_ThingStyle)style.GetValue(__0));
        SetMaterial(bill, (ThingDef)material.GetValue(__0));
        if ((bool)naming.GetValue(null)) rename.Invoke(null, [bill]);
        Add(bench, bill, -1);
        __result = true;
        return false;
    }

    private static bool Craft(ThingWithComps __0, RecipeDef __1, int __2)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync && __0 is Building_WorkTable bench && CanAdd(bench, __1, Multiplayer.RealPlayerFaction))
        {
            if (Warn(bench, __1)) return false;
            var bill = __1.MakeNewBill();
            if (bill is Bill_Production prod && __1.products.Count > 0)
            {
                prod.repeatMode = BillRepeatModeDefOf.RepeatCount;
                prod.repeatCount = Mathf.CeilToInt((float)__2 / __1.products[0].count);
            }
            Add(bench, bill, -1);
        }
        return false;
    }

    private static bool Insert(Building_WorkTable __0, Bill __1, int __2)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync) Add(__0, __1, __2);
        return false;
    }

    [SyncMethod(exposeParameters = [1], cancelIfAnyArgNull = true)]
    private static void Add(Building_WorkTable bench, Bill bill, int index)
    {
        if (refresh == null || !CanAdd(bench, bill.recipe, TickPatch.currentExecutingCmdFaction)) return;
        var stack = bench.BillStack;
        stack.AddBill(bill);
        if (index >= 0 && index < stack.Count) stack.Reorder(bill, index - stack.Count + 1);
        if (!TickPatch.currentExecutingCmdIssuedBySelf) return;
        refresh.SetValue(null, true);
        if (index >= 0) return;
        OnMainThread.Enqueue(() =>
        {
            if (!Multiplayer.InInterface || !Own(bench, Multiplayer.RealPlayerFaction) || !stack.Bills.Contains(bill)) return;
            pendingSelection = new(bill);
            if (Find.Selector.SingleSelectedThing != bench) CameraJumper.TryJumpAndSelect(bench);
        });
    }

    private static void SelectPending()
    {
        if (Multiplayer.Client == null || pendingSelection == null) return;
        var pending = pendingSelection;
        pendingSelection = null;
        if (!pending.TryGetTarget(out var bill) || bill.billStack?.billGiver is not Building_WorkTable bench ||
            lastTable.GetValue(null) != bench || !Own(bench, Multiplayer.RealPlayerFaction) ||
            !bench.BillStack.Bills.Contains(bill)) return;
        selectBill.Invoke(null, [bill, false]);
        scroll.Invoke(null, [false]);
    }

    private static bool Drop(List<Bill> __0, Vector2 __1, float __2, int ___draggedBillIndex)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync && (uint)___draggedBillIndex < __0.Count)
        {
            int index = (int)dropIndex.Invoke(null, [__0, __1, __2]);
            if ((uint)index < __0.Count && index != ___draggedBillIndex)
                Edit(__0[___draggedBillIndex], Change.Move, __0[index].loadID, null);
        }
        return false;
    }

    private enum Change { Move, Suspend, Adjust, Material }

    private static bool Plus(Bill_Production __0) => Adjust(__0, 1);
    private static bool Minus(Bill_Production __0) => Adjust(__0, -1);

    private static bool Adjust(Bill bill, int sign)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync) Edit(bill, Change.Adjust, sign * GenUI.CurrentAdjustmentMultiplier(), null);
        return false;
    }

    private static bool Suspend(Bill __0, bool __1)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync) Edit(__0, Change.Suspend, __1 ? 1 : 0, null);
        return false;
    }

    private static bool Material(object __0, Bill __2)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync && __2 != null) Edit(__2, Change.Material, 0, (ThingDef)material.GetValue(__0));
        return false;
    }

    private static void SetMaterial(Bill bill, ThingDef stuff)
    {
        if (stuff == null || bill.recipe.ProducedThingDef?.MadeFromStuff != true || bill.ingredientFilter == null ||
            !stuff.IsStuff || !stuff.stuffProps.CanMake(bill.recipe.ProducedThingDef)) return;
        bill.ingredientFilter.SetDisallowAll();
        bill.ingredientFilter.SetAllow(stuff, true);
    }

    [SyncMethod]
    private static void Edit(Bill bill, Change change, int value, ThingDef stuff)
    {
        if (refresh == null || bill?.billStack?.billGiver is not Building_WorkTable bench ||
            !Own(bench, TickPatch.currentExecutingCmdFaction) || !bench.BillStack.Bills.Contains(bill)) return;
        if (change == Change.Move)
        {
            var stack = bench.BillStack;
            int index = stack.Bills.FindIndex(b => b.loadID == value);
            if (index >= 0) stack.Reorder(bill, index - stack.IndexOf(bill));
        }
        else if (change == Change.Suspend) bill.suspended = value != 0;
        else if (change == Change.Material) SetMaterial(bill, stuff);
        else if (change == Change.Adjust && bill is Bill_Production prod)
        {
            if (prod.repeatMode == BillRepeatModeDefOf.Forever)
            {
                prod.repeatMode = BillRepeatModeDefOf.RepeatCount;
                prod.repeatCount = 1;
            }
            else if (prod.repeatMode == BillRepeatModeDefOf.TargetCount)
            {
                int delta = value * prod.recipe.targetCountAdjustment;
                prod.targetCount = Math.Max(0, prod.targetCount + delta);
                prod.unpauseWhenYouHave = Math.Max(0, prod.unpauseWhenYouHave + delta);
            }
            else if (prod.repeatMode == BillRepeatModeDefOf.RepeatCount)
                prod.repeatCount = Math.Max(0, prod.repeatCount + value);
        }
        refresh.SetValue(null, true);
    }
}
