using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

internal interface IColonyCommand
{
    Faction Owner { get; }
}

internal static class BuildingAccess
{
    // Diplomacy records eliminations in synchronized world data, including for late joiners.
    internal static bool Living(Faction faction) => PlayerRelations.Player(faction) &&
        Multiplayer.game?.worldComp?.eliminatedOwners?.Contains(faction.loadID) != true;

    internal static bool Allies(Faction actor, Faction owner) =>
        PlayerRelations.Allied(actor, owner) && Living(actor) && Living(owner);

    internal static bool Editable(Thing thing, Faction actor) =>
        thing != null && (thing.Faction == actor || Shared(thing, actor));

    internal static bool Shared(Thing thing, Faction actor) =>
        thing is Building or Blueprint && Allies(actor, thing.Faction) && Shareable(thing);

    internal static bool Shareable(Thing thing)
    {
        if (thing is Blueprint or Frame) return true;
        if (thing is IThingHolderWithDrawnPawn or Building_Casket { ContainedThing: Pawn }) return false;
        if (thing is not Building building || building is Building_GravEngine or Building_ShipComputerCore or
            Building_ShipReactor or Building_PodLauncher or Building_PassengerShuttle or Building_Throne or
            Building_MechGestator or Building_MechCharger or Building_MechRelay or Building_Enterable or
            Building_CryptosleepCasket or MapPortal) return false;
        foreach (var comp in building.AllComps)
            if (comp is CompTransporter or CompShuttle or CompLaunchable or CompPilotConsole or CompShipPart or
                CompBandNode or CompMechRelay or CompBiosculpterPod or CompAssignableToPawn_DeathrestCasket ||
                comp is IThingHolderWithDrawnPawn) return false;
        return true;
    }

    internal static bool Bills(Building table, Faction actor) =>
        PlayerRelations.Player(actor) && table is { Spawned: true } && Editable(table, actor);
}

internal static class CommandTarget
{
    static readonly Dictionary<Type, FieldInfo[]> fields = new();

    internal static Faction Owner(Thing thing)
    {
        if (thing is Pawn pawn) return Captivity.Captor(pawn) ?? pawn.Faction;
        if (thing is Plant plant && plant.TryGetComp<CompTreeConnection>()?.ConnectedPawn is { } gardener)
            return gardener.Faction;
        if (thing is UnfinishedThing unfinished && unfinished.boundBillInt is { deleted: false } bill &&
            bill.BoundUft == unfinished && bill.billStack?.billGiver is Building { Destroyed: false } table)
            return table.Faction;
        return ShipOwnership.Owner(thing) ?? thing?.Faction;
    }

    internal static void FilterSelection(List<object> selected, Faction actor)
    {
        selected.RemoveAll(item => item is Thing thing && Owner(thing) is { } owner &&
            owner != actor && PlayerRelations.Player(owner) && !BuildingAccess.Shared(thing, actor) || !Editable(item, actor));
    }

    internal static bool Shared(object target, Faction actor)
    {
        if (target is StorageGroup group)
            return group.members.Count > 0 && group.members.TrueForAll(member => Shared(member, actor));
        var owner = AlliedStorage.Owner(target);
        return owner == actor || PlayerRelations.Allied(actor, owner);
    }

    internal static bool Allowed(object target, Faction actor) => Check(target, actor, false);
    internal static bool Editable(object target, Faction actor) => Check(target, actor, true);

    static bool Check(object target, Faction actor, bool buildings)
    {
        if (target == null) return true;
        if (target is Thing item && NeutralItems.Owner(item, actor) != null) return false;
        switch (target)
        {
            case Zone zone: return AlliedStorage.Owner(zone) == actor;
            case Xenogerm implant: return Allowed(implant.targetPawn, actor);
            case HumanEmbryo embryo: return Allowed(embryo.implantTarget, actor);
            case HumanOvum ovum: return Allowed(ovum.fertilizingMan, actor);
            case Faction faction: return faction == actor || !PlayerRelations.Participating(faction);
            case Caravan caravan: return Allowed(caravan.Faction, actor);
            case Caravan_PathFollower path: return Allowed(path.caravan, actor);
            case Verse.AI.Group.Lord lord: return Allowed(lord.faction, actor);
            case MapPortal portal:
                return portal.Spawned && Allowed(Owner(portal), actor) &&
                    !portal.Map.lordManager.lords.Exists(l => l.LordJob is LordJob_LoadAndEnterPortal job &&
                        job.portal == portal && l.faction != actor);
            case Thing thing:
                if (thing is Building or Blueprint)
                    return Owner(thing) is not { } owner || owner == actor || !BuildingAccess.Living(owner) ||
                        buildings && BuildingAccess.Shared(thing, actor);
                return Allowed(Owner(thing), actor);
            case IColonyCommand command: return command.Owner == actor;
            case Precept_Role role: return ColonyIdeology.Allowed(role, actor);
            case Dialog_BeginRitual ritual: return ColonyIdeology.Allowed(ritual.ritual, actor) && Allowed(ritual.assignments, actor);
            case PawnRitualRoleSelectionWidget widget: return Allowed(widget.ritualAssignments, actor);
            case PriorityWork work: return Allowed(work.pawn, actor);
            case OutfitForcedHandler forced: return forced.forcedAps.TrueForAll(a => Allowed(a.Wearer, actor));
            case ShipJob job: return Allowed(ShipOwnership.Owner(job.transportShip) ?? job.transportShip?.shipThing?.Faction, actor);
            case ActivityGizmo activity: return Check(activity.thing, actor, buildings);
            case Dialog_RenameBuildingStorage_CreateNew rename: return Check(rename.building, actor, buildings);
            case RoyalTitlePermitWorker_Targeted permit: return Allowed(permit.CasterPawn, actor);
            case ThingComp comp: return Check(comp.parent, actor, buildings);
            case Gene gene: return Allowed(gene.pawn, actor);
            case GeneGizmo_Resource resource: return Allowed(resource.gene, actor);
            case Hediff hediff: return Allowed(hediff.pawn, actor);
            case Ability ability: return Allowed(ability.pawn, actor);
            case AbilityComp effect: return Allowed(effect.parent, actor);
            case Verb verb: return Check(verb.caster, actor, buildings);
            case MechanitorControlGroup group: return Allowed(group.Tracker?.Pawn, actor);
            case MechCarrierGizmo carrier: return Allowed(carrier.carrier, actor);
            case Dialog_CreateXenogerm dialog: return Check(dialog.geneAssembler, actor, buildings);
            case StorageSettings settings: return Shared(settings.owner, actor);
            case StorageGroup storage: return storage.members.TrueForAll(member => Check(member, actor, buildings));
            case Command_LoadToTransporter load: return Allowed(load.transComp, actor) && Allowed(load.transporters, actor);
            case Command_SetPlantToGrow plant:
                return Shared(plant.settable, actor) && (plant.settables == null ||
                    plant.settables.TrueForAll(s => Shared(s, actor)));
            case Command_SetTargetFuelLevel fuel: return Check(fuel.refuelable, actor, buildings) && Check(fuel.refuelables, actor, buildings);
            case IEnumerable<object> receivers when target is IEnumerable<Thing> or IEnumerable<ThingComp> or
                IEnumerable<IStorageGroupMember> or IEnumerable<IPlantToGrowSettable>:
                foreach (var receiver in receivers)
                    if (!Check(receiver, actor, buildings)) return false;
                return true;
            case LordJob_BestowingCeremony job: return Allowed(job.target, actor);
            case LordJob_Ritual ritual: return Allowed(ritual.lord?.faction ?? ritual.Organizer?.Faction, actor);
            case LordToil_BestowingCeremony_Wait wait: return Allowed(wait.target, actor);
            case Command_BestowerCeremony ceremony: return Allowed(ceremony.forPawn, actor);
        }

        // The caravan permit captures its own caller. The shared worker can still name an earlier map targeter.
        if (target.GetType().DeclaringType == typeof(RoyalTitlePermitWorker_CallShuttle) &&
            target.GetType().GetField("caravan")?.GetValue(target) is Caravan trip)
            return trip.Faction == actor && trip.Spawned &&
                target.GetType().GetField("caller")?.GetValue(target) is Pawn caller &&
                Owner(caller) == actor && trip.pawns.Contains(caller);

        // A compiler-generated closure can keep its receiver in an outer display class.
        var type = target.GetType();
        if (!fields.TryGetValue(type, out var links))
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), false))
                links = Array.FindAll(type.GetFields(flags), f => f.Name == "<>4__this" ||
                    f.Name.StartsWith("CS$<>8__locals", StringComparison.Ordinal) ||
                    type.DeclaringType == typeof(Dialog_BeginRitual) && (f.FieldType == typeof(Pawn) || f.FieldType == typeof(Precept_Role)) ||
                    f.FieldType == typeof(MechanitorControlGroup) || f.FieldType == typeof(Caravan) ||
                    f.FieldType == typeof(IStorageGroupMember) || f.Name == "bedsToAffect" ||
                    type.DeclaringType == typeof(Building_Bed) && f.Name == "myPawn" ||
                    type.DeclaringType == typeof(CompBandNode) && f.Name is "bandNodes" or "localPawn" ||
                    f.FieldType == typeof(Pawn) && (type.DeclaringType == typeof(Xenogerm) ||
                        type.DeclaringType == typeof(HumanEmbryo) || type.DeclaringType == typeof(HumanOvum) ||
                        type.DeclaringType == typeof(Building_GeneExtractor) || type.DeclaringType == typeof(CompPsylinkable)) ||
                    f.FieldType == typeof(Pawn) && (type.DeclaringType == typeof(PawnColumnWorker_ControlGroup) ||
                        type.DeclaringType == typeof(RoyalTitlePermitWorker_CallShuttle) && f.Name == "caller"));
            else if (type.Name.StartsWith("Pawn_", StringComparison.Ordinal) && type.GetField("pawn", flags) is { } pawn && pawn.FieldType == typeof(Pawn))
                links = [pawn];
            else links = [];
            fields.Add(type, links);
        }
        foreach (var link in links)
            if (type.DeclaringType == typeof(StorageGroupUtility) && link.GetValue(target) is IStorageGroupMember member)
            {
                if (!Shared(member, actor)) return false;
            }
            else if (link.Name == "bedsToAffect" && link.GetValue(target) is List<Building_Bed> beds)
            {
                foreach (var bed in beds)
                    if (bed != null && AlliedBeds.SupportsOwnerType(bed) && !Allowed(bed, actor)) return false;
            }
            else if (!Check(link.GetValue(target), actor, buildings)) return false;
        return true;
    }
}
