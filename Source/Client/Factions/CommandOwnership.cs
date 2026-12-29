using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Util;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

static class CommandOwnership
{
    // These registrations pass the receiver as argument zero. Later arguments can be foreign.
    static readonly HashSet<Type> firstArgumentTargets =
    [
        typeof(RedirectRitualDialogCast), typeof(RoyalTitlePermitWorker_DropResources), typeof(ShipUtility),
        typeof(CaravanShuttleUtility), typeof(WorldSelector), typeof(SettlementUtility), typeof(SettleInEmptyTileUtility),
        typeof(CancelDialogSplitCaravanCtor), typeof(DialogFormCaravanCtorPatch), typeof(FoodUtility),
        typeof(PawnColumnWorker_Designator), typeof(PawnColumnWorker_FollowDrafted), typeof(PawnColumnWorker_FollowFieldwork),
        typeof(PawnColumnWorker_Sterilize), typeof(MechanitorUtility), typeof(PawnBanishUtility)
    ];

    static bool OwnsCaptive(Pawn pawn, Faction actor) =>
        PlayerRelations.Player(actor) && (pawn.IsPrisoner ? pawn.HostFaction == actor : pawn.IsSlave && pawn.Faction == actor);

    static bool OwnsStack(BillStack stack, Faction actor) => stack?.billGiver switch
    {
        Building building => BuildingAccess.Bills(building, actor),
        Pawn pawn => Captivity.CanOperate(pawn, actor),
        _ => true
    };

    static bool Allowed(object obj, Faction actor) => obj switch
    {
        TabStorageWrapper storage => CommandTarget.Shared(storage.Storage, actor),
        PenAnimalsWrapper animals => CommandTarget.Editable(animals.PenMarker, actor),
        PenAutocutWrapper pen => CommandTarget.Editable(pen.PenMarker, actor),
        DefaultAutocutWrapper cut => CommandTarget.Editable(cut.AutoCut, actor),
        BillStack stack => OwnsStack(stack, actor),
        Bill bill => OwnsStack(bill.billStack, actor),
        BillConfigWrapper config => config.Bill != null && OwnsStack(config.Bill.billStack, actor),
        Pawn_GuestTracker guest => OwnsCaptive(guest.pawn, actor),
        ChoiceLetter_GrowthMoment letter => GrowthMomentSession.Recipient(letter) == actor,
        GrowthMomentSession growth => growth.Owner == actor,
        RitualSession ritual => ritual.owner == actor,
        PsychicRitualSession psychic => psychic.owner == actor,
        TransporterLoading loading => loading.faction == actor &&
            loading.transporters.All(t => CommandTarget.Allowed(t, actor)),
        CaravanFormingSession forming => CommandTarget.Allowed(forming.faction, actor),
        CaravanSplittingSession splitting => CommandTarget.Allowed(splitting.Caravan, actor),
        IColonyCommand command => command.Owner == actor,
        MapPortalSession portal => portal.owner == actor && portal.portal?.Spawned == true && CommandTarget.Allowed(portal.portal, actor),
        MpTradeSession session => PlayerRelations.Player(actor) && session.NegotiatorFaction == actor,
        MpTransferableReference reference => Allowed(reference.session, actor),
        _ => true
    };

    internal static bool CanLinkStorage(Faction actor)
    {
        var members = StorageGroupUtility.tmpMembers;
        if (members.Count == 0) return false;
        var owner = AlliedStorage.Owner(members[0]);
        foreach (var member in members)
            if (AlliedStorage.Owner(member) != owner || !CommandTarget.Shared(member, actor)) return false;
        return true;
    }

    internal static bool Field(object target, string path)
    {
        if (!PlayerRelations.Active) return true;
        var actor = TickPatch.currentExecutingCmdFaction;
        if (target is Pawn pawn)
        {
            if (path.Contains("/guest/")) return OwnsCaptive(pawn, actor);
            if (path.EndsWith("/playerSettings/medCare")) return Captivity.CanTreat(pawn, actor);
        }
        if (target is Zone_Fishing && path[(path.LastIndexOf('/') + 1)..] is "targetCount" or "repeatCount" or "unpauseAtCount" or
            "pauseWhenSatisfied" or "repeatMode" or "targetPopulationPct") return CommandTarget.Shared(target, actor);
        return Allowed(target, actor) && CommandTarget.Editable(target, actor);
    }

    internal static bool AchtungOrder(string method, object[] args, Faction actor)
    {
        if (!PlayerRelations.Player(actor)) return false;
        bool Owned(Pawn pawn) => pawn?.Faction == actor && !pawn.IsPrisoner;
        if (args[0] is Pawn single) return Owned(single);
        if (args[0] is not List<Pawn> pawns) return false;

        var statuses = method == "CancelDrafting" ? args[1] as List<bool> : null;
        if (method == "CancelDrafting" && statuses?.Count != pawns.Count) return false;
        for (int i = pawns.Count - 1; i >= 0; --i)
        {
            if (Owned(pawns[i])) continue;
            pawns.RemoveAt(i);
            statuses?.RemoveAt(i);
        }
        return pawns.Count > 0;
    }

    internal static bool Method(MethodInfo method, object target, object[] args, bool syncedSelection)
    {
        if (!PlayerRelations.Active) return true;
        var actor = TickPatch.currentExecutingCmdFaction;
        if (method.DeclaringType == typeof(IdeoDevelopmentUtility) && method.Name == nameof(IdeoDevelopmentUtility.ApplyChangesToIdeo))
            return args is [Ideo live, Ideo draft] && IdeoOwnership.CanApply(live, draft, actor);
        foreach (var arg in args)
            if (arg is Thing item && NeutralItems.Owner(item, actor) != null ||
                arg is LocalTargetInfo local && NeutralItems.Owner(local.Thing, actor) != null ||
                arg is Verse.AI.Job job && NeutralItems.Blocked(job, actor)) return false;
        if (method.DeclaringType?.FullName == "AchtungMod.MultiplayerSupport" && method.Name != "ApplySettings")
            return AchtungOrder(method.Name, args, actor);
        if (!Allowed(target, actor) || args.Any(arg => !Allowed(arg, actor))) return false;
        if (target is Bill_Production && method.Name is "SetStoreMode" or "SetIncludeGroup")
            return args.All(arg => arg is not ISlotGroup slot || AlliedBills.Accessible(slot, actor));
        if (target is DesignationManager && method.Name == nameof(DesignationManager.AddDesignation) &&
            args is [Designation { target.Thing: { } thing }])
            return OwnedDesignations.Allowed(thing, actor);
        if (method.DeclaringType == typeof(HealthCardUtility) && method.Name == nameof(HealthCardUtility.CreateSurgeryBill))
            return args[0] is Pawn patient && Captivity.CanOperate(patient, actor);
        if ((method.DeclaringType?.DeclaringType == typeof(LordJob_BestowingCeremony) ||
             method.DeclaringType?.DeclaringType == typeof(LordJob_Ritual)) &&
            method.Name == "<GetPawnGizmos>b__0")
            return AccessTools.Field(target.GetType(), "p").GetValue(target) is Pawn participant &&
                   CommandTarget.Allowed(participant, actor);
        if (method.DeclaringType == typeof(InstallBlueprintUtility))
            return args is [Thing install] && CommandTarget.Editable(install, actor) &&
                CommandTarget.Editable(InstallBlueprintUtility.ExistingBlueprintFor(install), actor);
        if (firstArgumentTargets.Contains(method.DeclaringType) || method.DeclaringType == typeof(MapPortalSession) && method.IsStatic)
            return args.Length > 0 && CommandTarget.Allowed(args[0], actor);
        if (method.IsStatic && args is [Patches.StylingData style, ..])
            return CommandTarget.Allowed(style.pawn, actor) && CommandTarget.Editable(style.stylingStation, actor) &&
                (style.apparelColors == null || style.apparelColors.Keys.All(a => a?.Wearer == style.pawn));
        if (method.IsStatic && args is [Verse.AI.Pawn_JobTracker jobs, ..]) return CommandTarget.Allowed(jobs, actor);
        if (method.DeclaringType == typeof(CaravanFormingUtility))
            return args.All(arg => CommandTarget.Allowed(arg, actor));
        if (method.DeclaringType == typeof(CaravanMergeUtility) || method.DeclaringType == typeof(WITab_Caravan_Gear))
            return Find.WorldSelector.selected.All(s => CommandTarget.Allowed(s, actor)) &&
                   args.All(arg => arg is not Pawn || CommandTarget.Allowed(arg, actor));
        if (target is ITargetingSource source && method.Name == nameof(ITargetingSource.OrderForceTarget) &&
            (source.Caster == null || !CommandTarget.Editable(source.Caster, actor))) return false;
        if (target is CompAssignableToPawn assignment && args.FirstOrDefault() is Pawn candidate)
        {
            if (!PlayerRelations.Player(actor)) return false;
            if (assignment.parent?.Faction != actor && !(assignment is CompAssignableToPawn_Bed &&
                assignment.parent is Building_Bed shared && AlliedBeds.Guest(shared, candidate))) return false;
            if (method.Name == nameof(CompAssignableToPawn.TryUnassignPawn))
                return assignment.assignedPawns.Contains(candidate) &&
                    (ModCompat.PersonalDoors.IsDoorList(assignment) || CommandTarget.Owner(candidate) == actor);
            if (CommandTarget.Owner(candidate) != actor) return false;
            if (assignment is CompAssignableToPawn_Bed bed && method.Name == nameof(CompAssignableToPawn.TryAssignPawn))
                return bed.parent is Building_Bed { Spawned: true, Medical: false, ForPrisoners: false } targetBed &&
                    candidate.Spawned && candidate.Map == targetBed.Map &&
                    (bed.assignedPawns.Contains(candidate) || AlliedBeds.CanClaim(targetBed, candidate)) &&
                    bed.CanAssignTo(candidate) && !bed.IdeoligionForbids(candidate);
        }
        if (target is Building_Bed bedTarget && method.Name == "set_Medical")
            return AlliedBeds.CanChange(bedTarget, actor);
        if (target is CompForbiddable toggle && method.Name == "set_Forbidden")
            return PlayerRelations.Player(actor) && NeutralItems.Owner(toggle.parent, actor) == null &&
                (toggle.parent is not (Building or Blueprint) || CommandTarget.Editable(toggle.parent, actor));
        if (syncedSelection && target is Blueprint_Build && method.Name == nameof(Blueprint_Build.ChangeStyleOfAllSelected))
            return CommandTarget.Editable(target, actor) && Find.Selector.selected.Count > 0;
        if (target is Zone_Growing && (method == MpMethodUtil.GetLambda(typeof(Zone_Growing), "GetGizmos", lambdaOrdinal: 1) ||
            method == MpMethodUtil.GetLambda(typeof(Zone_Growing), "GetGizmos", lambdaOrdinal: 3)) ||
            target is Zone_Fishing && method == MpMethodUtil.GetLambda(typeof(Zone_Fishing), "GetGizmos", lambdaOrdinal: 1))
            return CommandTarget.Shared(target, actor);
        if (!CommandTarget.Editable(target, actor)) return false;
        if (method.DeclaringType?.DeclaringType == typeof(StorageGroupUtility) &&
            method.Name == "<StorageGroupMemberGizmos>b__0")
            return CanLinkStorage(actor);
        if (method.DeclaringType == typeof(SyncMethods))
        {
            if (method.Name == "SyncedSetBabyFoodAllowed")
                return args[0] is Pawn_FoodRestrictionTracker food && CommandTarget.Owner(food.pawn) == actor;
            if (method.Name == "SyncDesiredGenepackState" && args[1] is CompGenepackContainer bank)
                return CommandTarget.Shared(bank.parent, actor);
            if (method.Name == "CompPlantable_AddCell")
                return CommandTarget.Allowed(args[1], actor);
            if (method.Name == "SyncTargeterInterruptingSelfCast")
                return CommandTarget.Allowed(args[0], actor) && CommandTarget.Allowed(args[1], actor);
            if (method.Name == "DoSyncBookcaseTryDrop")
                return CommandTarget.Editable(args[0], actor);
        }
        if (method.DeclaringType == typeof(SyncDelegates) && method.Name == "SyncedCreateImplantEmbryoBill")
            return CommandTarget.Allowed(args[0], actor) && CommandTarget.Allowed(args[1], actor);
        if (target is Building_GrowthVat && method.Name == nameof(Building_GrowthVat.SelectEmbryo))
            return CommandTarget.Allowed(args[0], actor);
        if (target is Building_Enterable && method.Name == nameof(Building_Enterable.SelectPawn))
            return CommandTarget.Allowed(args[0], actor);
        if (target is Building_GeneAssembler assembler && method.Name == nameof(Building_GeneAssembler.Start))
            return args[0] is List<Genepack> packs &&
                   packs.All(pack => assembler.GetGeneBankHoldingPack(pack) is { } bank &&
                       CommandTarget.Shared(bank.parent, actor));
        if (!syncedSelection) return true;

        // SyncUtil installed the selection serialized with this command.
        for (var type = method.DeclaringType; type != null; type = type.DeclaringType)
        {
            if (type == typeof(ITab_Bills))
                return Find.Selector.SingleSelectedThing is Building_WorkTable table && OwnsStack(table.billStack, actor);
            if (type == typeof(ITab_Pawn_Visitor))
                return Find.Selector.SingleSelectedThing is Pawn pawn && OwnsCaptive(pawn, actor);
        }
        return true;
    }
}

[HarmonyPatch(typeof(ITab_Pawn_Health), nameof(ITab_Pawn_Health.ShouldAllowOperations))]
static class CaptiveOperations
{
    static void Postfix(ITab_Pawn_Health __instance, ref bool __result)
    {
        if (__result && PlayerRelations.Active)
            __result = Captivity.CanOperate(__instance.PawnForHealth, Faction.OfPlayer);
    }
}

[HarmonyPatch(typeof(MedicalCareUtility), nameof(MedicalCareUtility.MedicalCareSelectButton))]
static class CaptiveMedicalCare
{
    static bool Prefix(Pawn pawn) => !PlayerRelations.Active || Captivity.CanTreat(pawn, Faction.OfPlayer);
}
