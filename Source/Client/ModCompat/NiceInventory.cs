using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class NiceInventory
{
    private static MethodInfo remove, wear, drop, equip, store, pickup, selected;
    private static FieldInfo lastPawn;
    internal static bool Active => lastPawn != null;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "NiceInventoryTab.";
        const string commands = root + "CommandUtility";
        const string tile = root + "InventoryAddUtility";
        const string optimizer = root + "Dialog_OptimizeEquipment";
        const string tab = root + "ITab_Pawn_Gear_Patch";
        var plan = new ModPatches(assembly, typeof(NiceInventory));
        lastPawn = AccessTools.Field(assembly.GetType(tab, true), "lastPawn") ?? throw new MissingFieldException(tab);
        plan.Add(tab, "Prefix", "static Boolean(ITab_Pawn_Gear,Vector2&)", nameof(Begin), finalizer: nameof(End));
        plan.Add(root + "Utils", "get_InDevMode", "static Boolean()", nameof(SinglePlayer));
        plan.Add(root + "BillFinished_Patch", "Postfix", "static Void(Toil&)", nameof(SinglePlayer));
        var settings = assembly.GetType(root + "Settings", true);
        autoWear = settings.GetField("EnableAutoWear") ?? throw new MissingFieldException("EnableAutoWear");
        autoName = settings.GetField("AutoRenameBillLabel") ?? throw new MissingFieldException("AutoRenameBillLabel");
        plan.Add(root + "CraftableItem", "AddWorkTable", "Void(Building_WorkTable,RecipeDef,Precept_Building,String)", nameof(OwnTable));
        plan.Add(root + "BillFinished_Patch", "TryGetExistingWearBill", "static Boolean(Pawn,ApparelLayerDef,Bill_ProductionWithUft&)", nameof(Existing));
        plan.Native(typeof(Bill_Production), nameof(Bill_Production.ExposeData), postfix: nameof(ExposeRequest));
        plan.Native(typeof(Apparel), nameof(Apparel.ExposeData), postfix: nameof(ExposeRequest));
        plan.Native(typeof(RecordsUtility), nameof(RecordsUtility.Notify_BillDone), postfix: nameof(Completed));
        plan.Native(typeof(ThingWithComps), nameof(ThingWithComps.SpawnSetup), postfix: nameof(Placed));
        plan.Add(commands, "CommandCreate", "static Void(Building_WorkTable,ThingDef,RecipeDef,ApparelLayerDef)", nameof(Create));
        plan.Add(commands, "CommandWear", "static Void(Pawn,Thing)", nameof(Loose));
        plan.Add(optimizer, "CommandWear", "Void()", nameof(Optimize));
        plan.Add(commands, "CommandRemoveToInventory", "static Void(Pawn,Thing,Boolean)", nameof(Remove));
        remove = plan.targets[^1].method;
        plan.Add(commands, "CommandWearFromInventory", "static Void(Pawn,Thing)", nameof(Wear));
        wear = plan.targets[^1].method;
        plan.Add(root + "JobDriver_WearFromInventory", "<MakeNewToils>b__7_0", "Void()", nameof(FinishWear));
        plan.Add(commands, "CommandDrop", "static Void(Pawn,Thing)", nameof(Drop));
        drop = plan.targets[^1].method;
        plan.Add(commands, "CommandEquipWeaponFromInventory", "static Void(Pawn,ThingWithComps)", nameof(Equip));
        equip = plan.targets[^1].method;
        plan.Add(commands, "CommandMoveWeaponToInventory", "static Void(Pawn,ThingWithComps)", nameof(Store));
        store = plan.targets[^1].method;
        plan.Add(tile, "QueuePickupJobs", "static Void(Pawn,ThingDef,Int32,Boolean)", nameof(Pickup));
        pickup = plan.targets[^1].method;
        plan.Add(tile, "QueueSelectedColonyItemJob", "static Void(Pawn,Thing,Boolean)", nameof(Select));
        selected = plan.targets[^1].method;
        plan.Add(tile, "QueueWeaponEquipJob", "static Boolean(Pawn,Thing)", nameof(Loose));
        plan.Add(tile, "IsAvailableMapItem", "static Boolean(Pawn,Thing,Area,Boolean)", nameof(Available));
        plan.Add(root + "ApparelSlotUtility", "CanTakeApparelFromColony", "static Boolean(Pawn,Thing,Boolean)", nameof(Available));
        void Forced(string type, string name, string args = "") =>
            plan.Add(root + type, name, $"Void({args})", change: il =>
                ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.OutfitForcedHandler.SetForced", 1,
                    AccessTools.Method(typeof(NiceInventory), nameof(Force))));
        Forced("ApparelGridSlot", "Draw");
        Forced("ApparelGridSlot+<>c__DisplayClass23_0", "<Draw>b__7");
        Forced("ApparelGridSlot+<>c__DisplayClass23_0", "<Draw>b__8");
        Forced("EquippedItem", "DrawLabelAndButtons", "Rect");
        Forced("EquippedItem", "<Draw>b__31_4");
        Forced("EquippedItem", "<Draw>b__31_5");
        Forced("NewEquippedItem", "DrawCornerActions", "Rect,Boolean");
        Forced("NewEquippedItem", "<HandleClick>b__30_1");
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static void Begin(ref bool __state) => NiceBills.Begin(ref __state);
    private static void End(bool __state) => NiceBills.End(__state);
    private static bool Available(Thing __1) => SinglePlayer() || __1 != null && ColonyStock.Usable(__1);
    private static bool Controlled(Pawn pawn) => MintMenus.Controlled(pawn, TickPatch.currentExecutingCmdFaction) &&
        !pawn.Downed && !pawn.InMentalState && pawn.Faction == Faction.OfPlayer;

    private sealed class Request
    {
        public int pawn, owner, bench, bill;
        public ApparelLayerDef layer;
    }

    private static readonly ConditionalWeakTable<object, Request> requests = new();
    private static FieldInfo autoWear, autoName;

    private static bool OwnTable(Building_WorkTable __0) => SinglePlayer() || NiceBills.Own(__0, Faction.OfPlayer);

    private static void ExposeRequest(object __instance)
    {
        if (SinglePlayer() || Scribe.mode is not (LoadSaveMode.LoadingVars or LoadSaveMode.Saving)) return;
        if (!requests.TryGetValue(__instance, out var value)) value = new Request();
        Scribe_Values.Look(ref value.pawn, "versusWearPawn");
        if (value.pawn == 0) return;
        Scribe_Values.Look(ref value.owner, "versusWearFaction");
        Scribe_Values.Look(ref value.bench, "versusWearTable");
        Scribe_Values.Look(ref value.bill, "versusWearBill");
        Scribe_Defs.Look(ref value.layer, "versusWearLayer");
        if (Scribe.mode == LoadSaveMode.LoadingVars) requests.Add(__instance, value);
    }

    private static Bill_ProductionWithUft Pending(Pawn pawn, ApparelLayerDef layer)
    {
        if (pawn?.Map == null || layer == null) return null;
        foreach (var table in pawn.Map.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>())
            if (NiceBills.Own(table, pawn.Faction))
                foreach (var bill in table.BillStack.Bills)
                    if (bill is Bill_ProductionWithUft production && requests.TryGetValue(bill, out var r) &&
                        r.owner == pawn.Faction.loadID && r.pawn == pawn.thingIDNumber && r.layer == layer &&
                        r.bill == bill.loadID && r.bench == table.thingIDNumber) return production;
        return null;
    }

    private static bool Existing(Pawn __0, ApparelLayerDef __1, ref Bill_ProductionWithUft __2, ref bool __result)
    {
        if (SinglePlayer()) return true;
        __2 = Pending(__0, __1);
        __result = __2 != null;
        return false;
    }

    private static bool Create(Building_WorkTable __0, ThingDef __1, RecipeDef __2, ApparelLayerDef __3)
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync && lastPawn.GetValue(null) is Pawn pawn && NiceBills.Own(__0, Multiplayer.RealPlayerFaction))
        {
            string label = (bool)autoName.GetValue(null) ? "NIT_AutoNameRecipe".Translate(__1.LabelCap, pawn.LabelShortCap).ToString() : "";
            Craft(pawn, __0, __1, __2, __3, (bool)autoWear.GetValue(null), label);
        }
        return false;
    }

    [SyncMethod]
    private static void Craft(Pawn pawn, Building_WorkTable bench, ThingDef product, RecipeDef def, ApparelLayerDef layer, bool wearAfter, string label)
    {
        if (!Active || pawn == null || !Controlled(pawn) || !NiceBills.CanAdd(bench, def, pawn.Faction) ||
            bench.Map != pawn.Map || product?.IsApparel != true || def.ProducedThingDef != product ||
            layer != null && !product.apparel.layers.Contains(layer)) return;
        if (wearAfter && Pending(pawn, layer) != null)
        {
            if (TickPatch.currentExecutingCmdIssuedBySelf)
                Messages.Message($"{pawn.LabelShortCap} already has a pending bill for this layer.", MessageTypeDefOf.RejectInput, false);
            return;
        }
        var bill = def.MakeNewBill();
        if (bill is Bill_Production production && !string.IsNullOrEmpty(label)) production.RenamableLabel = label;
        bench.BillStack.AddBill(bill);
        if (wearAfter && layer != null && bill is Bill_ProductionWithUft)
            requests.Add(bill, new Request { pawn = pawn.thingIDNumber, owner = pawn.Faction.loadID,
                bench = bench.thingIDNumber, bill = bill.loadID, layer = layer });
        if (TickPatch.currentExecutingCmdIssuedBySelf)
            Messages.Message("NIT_BillCreatedExpl".Translate(bench.LabelCap, pawn.NameShortColored), MessageTypeDefOf.TaskCompletion, false);
    }

    private static void Completed(Pawn __0, List<Thing> __1)
    {
        if (SinglePlayer() || __0.CurJob?.bill is not { } bill || !requests.TryGetValue(bill, out var request)) return;
        requests.Remove(bill);
        if (bill.loadID != request.bill || bill.billStack?.billGiver is not Building_WorkTable bench ||
            bench.thingIDNumber != request.bench || !NiceBills.Own(bench, __0.Faction) ||
            !NiceBills.Own(bench, Find.FactionManager.GetById(request.owner))) return;
        if (__1.Find(t => t is Apparel && t.def == bill.recipe.ProducedThingDef) is Apparel item)
            requests.Add(item, request);
    }

    private static void Placed(ThingWithComps __instance, Map __0, bool __1)
    {
        if (SinglePlayer() || __1 || __instance is not Apparel item || !requests.TryGetValue(item, out var request)) return;
        requests.Remove(item);
        var pawn = __0.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.thingIDNumber == request.pawn);
        if (pawn?.Faction?.loadID != request.owner || pawn.Downed ||
            pawn.Faction != Faction.OfPlayer && !BuildingAccess.Allies(pawn.Faction, Faction.OfPlayer) ||
            !__0.listerBuildings.AllBuildingsColonistOfClass<Building_WorkTable>().Any(b =>
                b.thingIDNumber == request.bench && NiceBills.Own(b, pawn.Faction))) return;
        using var scope = pawn.Faction == Faction.OfPlayer ? null : new FactionMapScope(__0, pawn.Faction);
        if (!pawn.IsColonistPlayerControlled || !CanWear(pawn, item) || !ColonyStock.Usable(item)) return;
        var job = JobMaker.MakeJob(JobDefOf.Wear, item);
        job.playerForced = true;
        pawn.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
    }

    private static bool Loose(Pawn __0, Thing __1)
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync && __1 != null) MintMenus.Order(__0, __1, -1, false);
        return false;
    }

    private static bool Optimize(Pawn ___pawn, List<Apparel> ___FinalApparel)
    {
        if (SinglePlayer()) return true;
        if (Multiplayer.ShouldSync && ___pawn.apparel != null && ___FinalApparel != null)
            Outfit(___pawn, ___pawn.apparel.WornApparel.ToArray(), ___FinalApparel.ToArray());
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Outfit(Pawn pawn, Apparel[] before, Apparel[] after)
    {
        if (!Active || !Controlled(pawn) || pawn.apparel == null ||
            !pawn.apparel.WornApparel.SequenceEqual(before) || after.Any(a => a == null) ||
            after.Distinct().Count() != after.Length) return;
        var removeItems = before.Except(after).OrderBy(a => a.thingIDNumber).ToList();
        var putOn = after.Except(before).OrderBy(a => a.thingIDNumber).ToList();
        if (removeItems.Any(a => !MintMenus.CanRemove(pawn, a, pawn.Faction) || a.def.destroyOnDrop) ||
            putOn.Any(a => !a.Spawned || a.Map != pawn.Map || a.Fogged() || a.IsBurning() ||
                !ColonyStock.Usable(a) || !CommandTarget.Allowed(a, pawn.Faction) || !CanWear(pawn, a) ||
                !pawn.CanReserveAndReach(a, PathEndMode.ClosestTouch, Danger.Deadly) ||
                after.Any(b => b != a && !ApparelUtility.CanWearTogether(a.def, b.def, pawn.RaceProps.body)))) return;

        bool first = true;
        foreach (var item in removeItems.Concat(putOn))
        {
            var job = JobMaker.MakeJob(item.Wearer == pawn ? JobDefOf.RemoveApparel : JobDefOf.Wear, item);
            job.playerForced = true;
            if (first)
            {
                if (!pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc)) return;
                first = false;
            }
            else pawn.jobs.jobQueue.EnqueueLast(job, JobTag.Misc);
        }
    }

    private static bool Remove(Pawn __0, Thing __1) => Send(__0, __1, Action.Remove);
    private static bool Wear(Pawn __0, Thing __1) => Send(__0, __1, Action.Wear);
    private static bool Drop(Pawn __0, Thing __1) => Send(__0, __1, Action.Drop);
    private static bool Equip(Pawn __0, Thing __1) => Send(__0, __1, Action.Equip);
    private static bool Store(Pawn __0, Thing __1) => Send(__0, __1, Action.Store);

    private enum Action { Remove, Wear, Drop, Equip, Store, Force, Clear, Take }

    private static void Force(OutfitForcedHandler handler, Apparel item, bool forced)
    {
        if (SinglePlayer()) handler.SetForced(item, forced);
        else if (item?.Wearer?.outfits?.forcedHandler == handler)
            Send(item.Wearer, item, forced ? Action.Force : Action.Clear);
    }

    private static bool Send(Pawn pawn, Thing item, Action action)
    {
        if (SinglePlayer() || Multiplayer.ExecutingCmds) return true;
        if (Multiplayer.ShouldSync) Transfer(pawn, item, action);
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Transfer(Pawn pawn, Thing item, Action action)
    {
        if (drop == null || !Controlled(pawn) || item.Destroyed || pawn.inventory == null) return;
        bool carried = pawn.inventory.innerContainer.Contains(item);
        bool worn = MintMenus.CanRemove(pawn, item, pawn.Faction);
        switch (action)
        {
            case Action.Remove when worn && item is Apparel:
                remove.Invoke(null, [pawn, item, true]);
                break;
            case Action.Wear when carried && item is Apparel ap && CanWear(pawn, ap):
                wear.Invoke(null, [pawn, ap]);
                break;
            case Action.Drop when worn || carried && !item.def.destroyOnDrop:
                drop.Invoke(null, [pawn, item]);
                break;
            case Action.Equip when carried && item is ThingWithComps && item.def.IsWeapon && pawn.equipment != null &&
                EquipmentUtility.CanEquip(item, pawn) && !pawn.WorkTagIsDisabled(WorkTags.Violent) &&
                (pawn.equipment.Primary == null || MintMenus.CanRemove(pawn, pawn.equipment.Primary, pawn.Faction)):
                equip.Invoke(null, [pawn, item]);
                break;
            case Action.Store when worn && pawn.equipment?.Primary == item:
                store.Invoke(null, [pawn, item]);
                break;
            case Action.Force or Action.Clear when worn && item is Apparel apparel:
                pawn.outfits?.forcedHandler.SetForced(apparel, action == Action.Force);
                break;
            case Action.Take when item.Spawned && item.Map == pawn.Map && ColonyStock.Usable(item):
                selected.Invoke(null, [pawn, item, false]);
                break;
        }
    }

    private static bool CanWear(Pawn pawn, Apparel item) => pawn.apparel != null && !item.Destroyed &&
        EquipmentUtility.CanEquip(item, pawn) && item.PawnCanWear(pawn, ignoreGender: true) &&
        ApparelUtility.HasPartsToWear(pawn, item.def) && !pawn.apparel.WouldReplaceLockedApparel(item);

    private static bool FinishWear(JobDriver __instance)
    {
        if (SinglePlayer()) return true;
        var pawn = __instance.pawn;
        var inventory = pawn.inventory?.innerContainer;
        bool worn = false;
        if (__instance.job.targetA.Thing is Apparel item && inventory?.Contains(item) == true &&
            CanWear(pawn, item) && pawn.apparel.CanWearWithoutDroppingAnything(item.def) && inventory.Remove(item))
        {
            try
            {
                pawn.apparel.Wear(item);
                worn = item.Wearer == pawn;
            }
            finally
            {
                if (!item.Destroyed && !item.Spawned && item.ParentHolder == null && !inventory.TryAdd(item))
                    GenPlace.TryPlaceThing(item, pawn.Position, pawn.Map, ThingPlaceMode.Near);
            }
        }
        __instance.EndJobWith(worn ? JobCondition.Succeeded : JobCondition.Incompletable);
        return false;
    }

    private static bool Select(Pawn __0, Thing __1, bool __2) =>
        __2 ? Loose(__0, __1) : Send(__0, __1, Action.Take);

    private static bool Pickup(Pawn __0, ThingDef __1, int __2, bool __3)
    {
        if (SinglePlayer() || Multiplayer.ExecutingCmds) return true;
        if (Multiplayer.ShouldSync) Take(__0, __1, __2, __3);
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Take(Pawn pawn, ThingDef def, int count, bool weapons)
    {
        if (pickup != null && Controlled(pawn) && count > 0) pickup.Invoke(null, [pawn, def, count, weapons]);
    }
}
