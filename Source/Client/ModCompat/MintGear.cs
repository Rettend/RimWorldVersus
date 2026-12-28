using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static partial class MintMenus
{
    private const string GearWindow = "DubsMintMenus.MintPawns_Gear";
    private const string StockPicker = "DubsMintMenus.MintPawns_StockPicker";
    private static System.Type gearButton;
    private static MethodInfo equip, drop, isGearJob;
    private static FieldInfo dragged;

    private static void Gear(ModPatches plan)
    {
        gearButton = plan.Method(GearWindow + "Button", "Activate", "Void()").DeclaringType;
        plan.Method(GearWindow + "Button", "get_Disabled", "Boolean()");
        plan.Add(GearWindow, "get_Pawns", "List`1()", prefix: nameof(GearPawns));
        plan.Add(GearWindow, "AllMapGear", "List`1()", postfix: nameof(AvailableGear));
        plan.Add(GearWindow, "DoWindowContents", "Void(Rect)", prefix: nameof(BeginGear), finalizer: nameof(EndGear));
        plan.Add(GearWindow, "ItemTip", "static String(Thing)", prefix: nameof(BeginPreview), finalizer: nameof(EndGear));
        plan.Add(GearWindow, "ExtraOnGUI", "Void()", prefix: nameof(BeginPreview), finalizer: nameof(EndGear));
        plan.Add(GearWindow, "DoWeaponStats", "Void(Thing,Rect)", change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.Selector.get_SingleSelectedThing", 2, Hook(nameof(Comparison))));
        plan.Add(GearWindow, "TryEquipDraggedItem", "Void(Pawn)", prefix: nameof(EquipDragged), change: il =>
            ModPatches.Replace(il, OpCodes.Call, "RimWorld.EquipmentUtility.GetPersonaWeaponConfirmationText", 1, Hook(nameof(Confirmation))));
        equip = plan.targets[^1].method;
        dragged = equip.DeclaringType.GetField("draggedItem", BindingFlags.Instance | BindingFlags.NonPublic);
        plan.Add(GearWindow, "InterfaceDrop", "Void(Thing)", prefix: nameof(DropGear));
        drop = plan.targets[^1].method;
        isGearJob = plan.Method(GearWindow, "IsGearJob", "static Boolean(Job)");
        plan.Add(GearWindow, "DoPawnRow", "Void(Rect,Pawn)", change: il =>
        {
            void Redirect(string method, int n, string hook) =>
                ModPatches.Replace(il, OpCodes.Callvirt, method, n, Hook(hook));
            Redirect("RimWorld.Pawn_SkillTracker.GetSkill", 2, nameof(PreviewSkill));
            Redirect("RimWorld.Pawn_InventoryStockTracker.GetCurrentEntryFor", 1, nameof(PreviewStock));
            Redirect("Verse.Pawn.get_CurJob", 9, nameof(PreviewJob));
            Redirect("Verse.AI.Job.GetReport", 5, nameof(Report));
            ModPatches.Replace(il, OpCodes.Call, GearWindow + ".IsGearJob", 1, Hook(nameof(VisibleJob)));
            Redirect("Verse.AI.Pawn_JobTracker.EndCurrentJob", 2, nameof(StopCurrent));
            Redirect("Verse.AI.JobQueue.Extract", 1, nameof(StopQueued));
            int i = il.FindIndex(c => c.Calls(Hook(nameof(StopQueued))));
            il.Insert(i, new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(il[i]));
        });
        plan.Add(StockPicker, "DoWindowContents", "Void(Rect)", prefix: nameof(BeginPreview), finalizer: nameof(EndGear), change: il =>
            ModPatches.Replace(il, OpCodes.Stfld, "RimWorld.InventoryStockEntry.thingDef", 1, Hook(nameof(ApplyStock))));

        static MethodInfo Hook(string name) => AccessTools.Method(typeof(MintMenus), name);
    }

    internal static bool Controlled(Pawn pawn, Faction actor) =>
        PlayerRelations.Player(actor) && pawn?.Faction == actor && pawn is { Spawned: true, Dead: false, IsPrisoner: false } &&
        pawn.Map == Find.CurrentMap && CommandTarget.Owner(pawn) == actor &&
        pawn.IsColonistPlayerControlled;

    private static bool GearPawns(string ___sortmode, ref List<Pawn> __result)
    {
        if (SinglePlayer()) return true;
        IEnumerable<Pawn> source = ___sortmode == "Bar"
            ? Find.ColonistBar.Entries.Select(e => e.pawn)
            : Find.CurrentMap.mapPawns.FreeColonistsSpawned;
        var pawns = source.Where(p => Controlled(p, Faction.OfPlayer));
        __result = (___sortmode switch
        {
            "A-Z" => pawns.OrderBy(p => p.LabelCap),
            "Health" => pawns.OrderByDescending(p => p.HealthScale),
            "Shooting" => pawns.OrderByDescending(p => PreviewSkill(p.skills, SkillDefOf.Shooting).Level),
            "Melee" => pawns.OrderByDescending(p => PreviewSkill(p.skills, SkillDefOf.Melee).Level),
            _ => pawns
        }).ToList();
        return false;
    }

    private static SkillRecord PreviewSkill(Pawn_SkillTracker tracker, SkillDef skill)
    {
        var record = tracker.GetSkill(skill);
        if (SinglePlayer()) return record;
        var pawn = tracker.pawn;
        var preview = new SkillRecord(pawn, skill)
            { levelInt = record.levelInt, xpSinceLastLevel = record.xpSinceLastLevel };
        var disabled = pawn.cachedDisabledWorkTypes;
        var permanent = pawn.cachedDisabledWorkTypesPermanent;
        try { _ = preview.Level; }
        finally
        {
            pawn.cachedDisabledWorkTypes = disabled;
            pawn.cachedDisabledWorkTypesPermanent = permanent;
        }
        return preview;
    }

    private static bool VisibleJob(Job job) => SinglePlayer() ? (bool)isGearJob.Invoke(null, [job]) :
        job != null && (job.def == JobDefOf.Equip || job.def == JobDefOf.Wear) && Loose(job.targetA.Thing, Faction.OfPlayer);

    private static Job PreviewJob(Pawn pawn)
    {
        var job = pawn.CurJob;
        if (SinglePlayer() || job != null && (job.def != JobDefOf.Equip && job.def != JobDefOf.Wear || VisibleJob(job))) return job;
        return new Job();
    }

    private static string Report(Job job, Pawn pawn) =>
        SinglePlayer() ? job.GetReport(pawn) : pawn.jobs.curDriver?.GetReport() ?? "";

    private static Thing Comparison(Selector selector)
    {
        var selected = selector.SingleSelectedThing;
        return SinglePlayer() || selected is Pawn pawn && Controlled(pawn, Faction.OfPlayer) ? selected : null;
    }

    private static Pawn Wearer(Thing item) =>
        item?.ParentHolder is Pawn_EquipmentTracker or Pawn_ApparelTracker ? item.ParentHolder.ParentHolder as Pawn : null;

    private static bool Loose(Thing item, Faction actor) =>
        item is { Spawned: true } && item.Map == Find.CurrentMap && !item.Fogged() &&
        (item is Apparel || item.def.IsWeapon && item.def != ThingDefOf.WoodLog && item.def != ThingDefOf.Beer) &&
        PlayerRelations.Player(actor) && actor == Faction.OfPlayer && CommandTarget.Allowed(item, actor) && ColonyStock.Available(item);

    private static void AvailableGear(ref List<Thing> __result)
    {
        if (!SinglePlayer()) __result = __result.Where(t => Loose(t, Faction.OfPlayer)).ToList();
    }

    private static bool BeginGear(ref Thing ___draggedItem, ref bool __state)
    {
        if (SinglePlayer()) return true;
        if (!Multiplayer.InInterface || Find.CurrentMap == null) return false;
        BeginPreview(ref __state);
        if (___draggedItem != null && !Loose(___draggedItem, Faction.OfPlayer) && !Controlled(Wearer(___draggedItem), Faction.OfPlayer))
            ___draggedItem = null;
        return true;
    }

    private static void BeginPreview(ref bool __state)
    {
        if (SinglePlayer()) return;
        Rand.PushState();
        __state = true;
    }

    private static void EndGear(bool __state)
    {
        if (__state) Rand.PopState();
    }

    private static string Confirmation(Thing item, Pawn pawn) =>
        SinglePlayer() ? EquipmentUtility.GetPersonaWeaponConfirmationText(item, pawn) : null;

    private static bool EquipDragged(Pawn __0, ref Thing ___draggedItem, ref bool ___droppedDraggedItem)
    {
        if (SinglePlayer()) return true;
        if (!Multiplayer.InInterface) return TickPatch.currentExecutingCmdFaction != null;
        var item = ___draggedItem;
        ___draggedItem = null;
        ___droppedDraggedItem = false;
        if (!Multiplayer.ShouldSync || !Controlled(__0, Faction.OfPlayer) || item == null) return false;
        var source = Wearer(item);
        if (source == null ? !Loose(item, Faction.OfPlayer) : !CanRemove(source, item, Faction.OfPlayer)) return false;
        var text = EquipmentUtility.GetPersonaWeaponConfirmationText(item, __0);
        void Send()
        {
            if (Multiplayer.ShouldSync && Controlled(__0, Faction.OfPlayer) &&
                (source == null ? Loose(item, Faction.OfPlayer) : CanRemove(source, item, Faction.OfPlayer)))
                Order(__0, item, source?.thingIDNumber ?? -1, false);
        }
        if (text.NullOrEmpty()) Send();
        else Find.WindowStack.Add(new Dialog_MessageBox(text, "Yes".Translate(), Send, "No".Translate()));
        return false;
    }

    internal static bool CanRemove(Pawn pawn, Thing item, Faction actor) =>
        Controlled(pawn, actor) && !pawn.Downed && Wearer(item) == pawn &&
        (!pawn.IsQuestLodger() || EquipmentUtility.QuestLodgerCanUnequip(item, pawn)) &&
        (item is Apparel ap ? pawn.apparel.WornApparel.Contains(ap) && !pawn.apparel.IsLocked(ap)
            : item is ThingWithComps eq && pawn.equipment.AllEquipmentListForReading.Contains(eq));

    private static bool DropGear(Thing __0)
    {
        if (SinglePlayer()) return true;
        if (!Multiplayer.InInterface) return TickPatch.currentExecutingCmdFaction != null;
        var pawn = Wearer(__0);
        if (Multiplayer.ShouldSync && CanRemove(pawn, __0, Faction.OfPlayer))
            Order(pawn, __0, pawn.thingIDNumber, true);
        return false;
    }

    [SyncMethod(context = SyncContext.QueueOrder_Down, cancelIfAnyArgNull = true)]
    internal static void Order(Pawn pawn, Thing item, int sourceId, bool remove)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!Controlled(pawn, actor) || pawn.Downed || actor != Faction.OfPlayer) return;
        if (equip == null)
        {
            if (!NiceInventory.Active || remove || sourceId != -1 || !Loose(item, actor) || item.IsBurning() ||
                !pawn.CanReserveAndReach(item, PathEndMode.ClosestTouch, Danger.Deadly) || !EquipmentUtility.CanEquip(item, pawn)) return;
            if (item is Apparel ap)
            {
                if (pawn.apparel == null || pawn.apparel.WouldReplaceLockedApparel(ap) || !ApparelUtility.HasPartsToWear(pawn, item.def)) return;
            }
            else if (!item.def.IsWeapon || pawn.equipment == null || pawn.WorkTagIsDisabled(WorkTags.Violent)) return;
            pawn.jobs.TryTakeOrderedJob(JobMaker.MakeJob(item is Apparel ? JobDefOf.Wear : JobDefOf.Equip, item), JobTag.Misc);
            return;
        }
        var source = Wearer(item);
        if ((source?.thingIDNumber ?? -1) != sourceId || source != null && !CanRemove(source, item, actor)) return;

        // Mint reads only draggedItem on this path. Never construct a window or replay another client's drag.
        var receiver = RuntimeHelpers.GetUninitializedObject(equip.DeclaringType);
        if (remove)
        {
            if (source == pawn) drop.Invoke(receiver, [item]);
            return;
        }
        if (source == pawn || item is not Apparel && pawn.IsQuestLodger() && !EquipmentUtility.QuestLodgerCanEquip(item, pawn) ||
            item is Apparel && pawn.IsMutant && pawn.mutant.Def.disableApparel) return;
        if (source != null)
        {
            // Native Equip and Wear require a spawned target, even when dragging between two pawn rows.
            int owner = LooseItemWealth.Owner(source.Position, source.Map.MpComp().Residents, actor.loadID);
            if (owner >= 0 && !AlliedStorage.InGroup(source.Map, actor, owner)) return;
            if (item.def.destroyOnDrop || !EquipmentUtility.CanEquip(item, pawn) ||
                !pawn.CanReach(source, PathEndMode.ClosestTouch, Danger.Deadly)) return;
            if (item is Apparel apparel)
            {
                if (pawn.apparel == null || pawn.apparel.WouldReplaceLockedApparel(apparel) ||
                    !ApparelUtility.HasPartsToWear(pawn, item.def) || !source.apparel.TryDrop(apparel, out var result)) return;
                item = result;
            }
            else
            {
                if (!item.def.IsWeapon || pawn.equipment == null || pawn.WorkTagIsDisabled(WorkTags.Violent) ||
                    item.def.IsRangedWeapon && pawn.WorkTagIsDisabled(WorkTags.Shooting) ||
                    !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) ||
                    !source.equipment.TryDropEquipment((ThingWithComps)item, out var result, source.Position)) return;
                item = result;
            }
        }
        if (!Loose(item, actor) || item.IsBurning() || !pawn.CanReserveAndReach(item, PathEndMode.ClosestTouch, Danger.Deadly)) return;
        dragged.SetValue(receiver, item);
        equip.Invoke(receiver, [pawn]);
    }

    private static void StopCurrent(Pawn_JobTracker tracker, JobCondition condition, bool start, bool pool)
    {
        if (SinglePlayer()) tracker.EndCurrentJob(condition, start, pool);
        else if (Multiplayer.ShouldSync && Controlled(tracker.pawn, Faction.OfPlayer))
            Cancel(tracker.pawn, tracker.curJob.loadID, false);
    }

    private static QueuedJob StopQueued(JobQueue queue, Job job, Pawn pawn)
    {
        if (SinglePlayer()) return queue.Extract(job);
        if (Multiplayer.ShouldSync && Controlled(pawn, Faction.OfPlayer)) Cancel(pawn, job.loadID, true);
        return null;
    }

    [SyncMethod]
    private static void Cancel(Pawn pawn, int id, bool queued)
    {
        if (!Controlled(pawn, TickPatch.currentExecutingCmdFaction)) return;
        var jobs = pawn.jobs;
        var job = FindJob(jobs, id, queued);
        if (job == null || job.def != JobDefOf.Equip && job.def != JobDefOf.Wear) return;
        if (queued) jobs.jobQueue.Extract(job)?.Cleanup(pawn, true);
        else jobs.EndCurrentJob(JobCondition.InterruptForced);
    }

    private static Job FindJob(Pawn_JobTracker jobs, int id, bool queued) =>
        queued ? jobs.jobQueue.FirstOrDefault(q => q.job.loadID == id)?.job :
        jobs.curJob?.loadID == id ? jobs.curJob : null;

    private sealed class StockChoice(Pawn pawn, InventoryStockGroupDef group) : InventoryStockEntry
    {
        internal readonly Pawn pawn = pawn;
        internal readonly InventoryStockGroupDef group = group;
    }

    private static InventoryStockEntry PreviewStock(Pawn_InventoryStockTracker tracker, InventoryStockGroupDef group)
    {
        if (SinglePlayer()) return tracker.GetCurrentEntryFor(group);
        tracker.stockEntries.TryGetValue(group, out var entry);
        return new StockChoice(tracker.pawn, group)
            { count = entry?.count ?? group.min, thingDef = entry?.thingDef ?? group.DefaultThingDef };
    }

    private static void ApplyStock(InventoryStockEntry entry, ThingDef selected)
    {
        if (SinglePlayer()) entry.thingDef = selected;
        else if (entry is StockChoice choice && Multiplayer.ShouldSync && Controlled(choice.pawn, Faction.OfPlayer))
            Stock(choice.pawn, choice.group, selected, choice.count);
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Stock(Pawn pawn, InventoryStockGroupDef group, ThingDef selected, int count)
    {
        if (!Controlled(pawn, TickPatch.currentExecutingCmdFaction) || pawn.inventoryStock == null ||
            !group.thingDefs.Contains(selected)) return;
        pawn.inventoryStock.SetThingForGroup(group, selected);
        pawn.inventoryStock.SetCountForGroup(group, count);
    }
}
