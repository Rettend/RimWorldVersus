using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class HelpfulAllies
{
    private static Func<ModSettings> options;
    private static ModSettings Host(ModSettings local) => SinglePlayer() ? local : options();

    private static FieldInfo tend, rescue, enemies, beds, allowTend, allowRescue;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string patch = "PawnTendAndRescuePatch";
        var plan = new ModPatches(assembly, typeof(HelpfulAllies));
        var settings = assembly.GetType("AlliesAreHelpfulSettings", true);
        options = PawnSettings.Register("mpAllies", settings, "AlliesAreHelpfulMod");
        allowTend = settings.GetField("enableTendColonists") ?? throw new MissingFieldException("enableTendColonists");
        allowRescue = settings.GetField("enableRescueColonists") ?? throw new MissingFieldException("enableRescueColonists");
        FieldInfo Cache(string name) => AccessTools.Field(assembly.GetType(patch, true), name)
            ?? throw new MissingFieldException(name);
        tend = Cache("_cachedTendTargets");
        rescue = Cache("_cachedRescueTargets");
        enemies = Cache("_cachedEnemies");
        beds = Cache("_medicalBedsCache");
        plan.Add(patch, "UpdateCache", "static Void()", nameof(SinglePlayer));
        plan.Add(patch, "Postfix", "static Void(Pawn)", nameof(Prepare), finalizer: nameof(End),
            change: il =>
            {
                PawnSettings.Redirect(il, settings, typeof(HelpfulAllies), nameof(Host));
                ModPatches.Replace(il, OpCodes.Callvirt, "Verse.AI.JobQueue.EnqueueLast", 1,
                    AccessTools.Method(typeof(HelpfulAllies), nameof(RepeatRescue)));
            });
        return plan;
    }

    // The mod queues the same rescue twice, once through a null-conditional call and once directly.
    private static void RepeatRescue(JobQueue queue, Job job, JobTag? tag)
    {
        if (SinglePlayer()) queue.EnqueueLast(job, tag);
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static bool Prepare(Pawn __0, out Map __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        if (__0 is not { Spawned: true, Dead: false, Downed: false, Faction.IsPlayer: false, CurJob: not null } ||
            __0.IsPrisoner || !__0.RaceProps.Humanlike || Multiplayer.InInterface) return false;
        var map = __0.Map;
        var pawns = map.mapPawns.AllHumanlikeSpawned;
        var patients = pawns.Where(p => p.Downed && !p.Dead && p.CurrentBed() == null && p.ageTracker.AgeBiologicalYears > 2 &&
            PlayerRelations.Participating(p.HostFaction ?? p.Faction) && !__0.HostileTo(p.HostFaction ?? p.Faction) &&
            __0.CanReserveAndReach(p, PathEndMode.Touch, Danger.Some))
            .OrderBy(p => p.Position.DistanceToSquared(__0.Position)).ThenBy(p => p.thingIDNumber).ToList();
        var settings = options();
        foreach (var patient in patients)
        {
            var owner = patient.HostFaction ?? patient.Faction;
            map.PushFaction(owner, force: true);
            __state = map;
            if (HealthAIUtility.ShouldEverReceiveMedicalCareFromPlayer(patient))
            {
                bool treat = (bool)allowTend.GetValue(settings) && patient.health.HasHediffsNeedingTend();
                var bed = (bool)allowRescue.GetValue(settings) ? map.listerThings.ThingsInGroup(ThingRequestGroup.Bed)
                    .OfType<Building_Bed>().Where(b => b.Faction == owner && b.Medical && b.AnyUnoccupiedSleepingSlot &&
                        RestUtility.CanUseBedNow(b, patient, true, false, patient.GuestStatus) &&
                        !b.IsForbidden(__0) && __0.CanReserveAndReach(b, PathEndMode.OnCell, Danger.Some))
                    .OrderBy(b => b.Position.DistanceToSquared(patient.Position)).ThenBy(b => b.thingIDNumber)
                    .FirstOrDefault() : null;
                if (treat || bed != null)
                {
                    tend.SetValue(null, treat ? new List<Pawn> { patient } : new List<Pawn>());
                    rescue.SetValue(null, bed != null ? new List<Pawn> { patient } : new List<Pawn>());
                    beds.SetValue(null, bed != null ? new List<Building_Bed> { bed } : new List<Building_Bed>());
                    enemies.SetValue(null, pawns.Where(p => !p.Downed && p.HostileTo(owner)).ToList());
                    return true;
                }
            }
            __state = null;
            map.PopFaction();
        }
        return false;
    }

    private static void End(Map __state) => __state?.PopFaction();
}
