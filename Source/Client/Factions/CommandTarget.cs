using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class CommandTarget
{
    static readonly Dictionary<Type, FieldInfo[]> fields = new();

    internal static Faction Owner(Thing thing) =>
        thing is Pawn pawn ? Captivity.Captor(pawn) ?? pawn.Faction : ShipOwnership.Owner(thing) ?? thing?.Faction;

    internal static bool Allowed(object target, Faction actor)
    {
        if (target == null) return true;
        switch (target)
        {
            case Thing thing:
                var owner = Owner(thing);
                return owner == actor || !PlayerRelations.Participating(owner);
            case ShipJob job: return Allowed(job.transportShip?.shipThing, actor);
            case RoyalTitlePermitWorker_Targeted permit: return Allowed(permit.CasterPawn, actor);
            case ThingComp comp: return Allowed(comp.parent, actor);
            case Gene gene: return Allowed(gene.pawn, actor);
            case GeneGizmo_Resource resource: return Allowed(resource.gene, actor);
            case Hediff hediff: return Allowed(hediff.pawn, actor);
            case Ability ability: return Allowed(ability.pawn, actor);
            case AbilityComp effect: return Allowed(effect.parent, actor);
            case Verb verb: return Allowed(verb.caster, actor);
            case MechanitorControlGroup group: return Allowed(group.Tracker?.Pawn, actor);
            case MechCarrierGizmo carrier: return Allowed(carrier.carrier, actor);
            case Dialog_CreateXenogerm dialog: return Allowed(dialog.geneAssembler, actor);
            case StorageSettings settings: return Allowed(settings.owner as Thing, actor);
            case Command_LoadToTransporter load: return Allowed(load.transComp, actor);
            case Command_SetPlantToGrow plant: return Allowed(plant.settable as Thing, actor);
            case Command_SetTargetFuelLevel fuel: return Allowed(fuel.refuelable, actor);
            case LordJob_BestowingCeremony job: return Allowed(job.target, actor);
            case LordToil_BestowingCeremony_Wait wait: return Allowed(wait.target, actor);
            case Command_BestowerCeremony ceremony: return Allowed(ceremony.forPawn, actor);
        }

        // A compiler-generated closure can keep its receiver in an outer display class.
        var type = target.GetType();
        if (!fields.TryGetValue(type, out var links))
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), false))
                links = Array.FindAll(type.GetFields(flags), f => f.Name == "<>4__this" ||
                    f.Name.StartsWith("CS$<>8__locals", StringComparison.Ordinal) ||
                    f.FieldType == typeof(MechanitorControlGroup) ||
                    f.FieldType == typeof(Pawn) && (type.DeclaringType == typeof(PawnColumnWorker_ControlGroup) ||
                        type.DeclaringType == typeof(RoyalTitlePermitWorker_CallShuttle) && f.Name == "caller"));
            else if (type.Name.StartsWith("Pawn_", StringComparison.Ordinal) && type.GetField("pawn", flags) is { } pawn && pawn.FieldType == typeof(Pawn))
                links = [pawn];
            else links = [];
            fields.Add(type, links);
        }
        foreach (var link in links)
            if (!Allowed(link.GetValue(target), actor)) return false;
        return true;
    }
}
