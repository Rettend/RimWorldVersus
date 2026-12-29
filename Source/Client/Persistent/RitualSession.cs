using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace Multiplayer.Client.Persistent;

public class RitualSession : SemiPersistentSession, ITickingSession
{
    public Map map;
    public RitualData data;
    public Faction owner;

    internal bool Visible => !Factions.PlayerRelations.Active || owner == Multiplayer.RealPlayerFaction;

    public override Map Map => map;

    public RitualSession(Map map) : base(map)
    {
        this.map = map;
    }

    public RitualSession(Map map, RitualData data, Faction owner) : this(map)
    {
        this.owner = owner;
        this.data = data;
        this.data.assignments.session = this;
    }

    [SyncMethod]
    public void Remove()
    {
        map.MpComp().sessionManager.RemoveSession(this);
    }

    private bool Present(Pawn pawn) => pawn is { Spawned: true, Dead: false } && pawn.Map == map;

    private bool Available()
    {
        if (data?.assignments == null || !data.target.IsValid || data.target.Map != map ||
            data.target.Thing is { Spawned: false } ||
            Factions.PlayerRelations.Active && (!Factions.CommandTarget.Allowed(data.target.Thing, owner) ||
                !Factions.CommandTarget.Allowed(data.organizer, owner))) return false;

        if (data.obligation != null && (!data.obligation.StillValid ||
            data.ritual?.activeObligations?.Contains(data.obligation) != true)) return false;

        if (data.ritual == null && data.outcome == RitualOutcomeEffectDefOf.BestowingCeremony)
            return data.organizer?.GetLord() is { CurLordToil: LordToil_BestowingCeremony_Wait,
                LordJob: LordJob_BestowingCeremony job } && !job.ceremonyStarted &&
                job.bestower == data.organizer && Present(job.target) && job.target.Faction == owner &&
                job.targetSpot.ToTargetInfo(map) == data.target;

        return data.ritual?.behavior != null && Factions.ColonyIdeology.Allowed(data.ritual, owner) && (data.ritual.ideo == null ||
            data.ritual.ideo.PreceptsListForReading.Contains(data.ritual));
    }

    public void Tick()
    {
        if (data?.isGravshipRitual == true) return;
        if (!Available())
        {
            Remove();
            return;
        }

        var roles = data.assignments;
        for (int i = roles.AllCandidatePawns.Count - 1; i >= 0; --i)
        {
            var pawn = roles.AllCandidatePawns[i];
            if (Present(pawn)) continue;
            if (roles.RoleForPawn(pawn) is RitualRoleIdeoRoleChanger) roles.SetRoleChangeSelection(null);
            foreach (var assigned in roles.assignedRoles.Values) assigned.Remove(pawn);
            roles.SpectatorsForReading.Remove(pawn);
            roles.NonAssignablePawns.Remove(pawn);
            if (roles.selectedPawn == pawn) roles.selectedPawn = null;
            roles.ForcedRolesForReading?.RemoveAll((_, p) => p == pawn);
            roles.AllCandidatePawns.RemoveAt(i);
        }
    }

    internal int[] Snapshot()
    {
        var roles = data.assignments;
        var target = data.target;
        var result = new List<int>
        {
            map.uniqueID, target.Thing?.thingIDNumber ?? -1, target.Cell.x, target.Cell.z,
            roles.selectedPawn?.thingIDNumber ?? -1, roles.RoleChangeSelection?.Id ?? -1
        };
        foreach (var role in roles.AllRolesForReading)
        {
            result.Add(-1);
            foreach (var pawn in roles.AssignedPawns(role)) result.Add(pawn.thingIDNumber);
        }
        result.Add(-1);
        foreach (var pawn in roles.SpectatorsForReading) result.Add(pawn.thingIDNumber);
        return result.ToArray();
    }

    private RitualRoleAssignments Revalidate()
    {
        if (!Available() || data.organizer != null && !Present(data.organizer)) return null;
        var old = data.assignments;
        var ritual = data.ritual;
        if (ritual != null)
        {
            if (data.organizer != null && GatheringsUtility.AnyLordJobPreventsNewRituals(map) ||
                ritual.behavior.CanStartRitualNow(data.target, ritual, old.selectedPawn, old.ForcedRolesForReading) != null ||
                !ritual.behavior.CanExecuteOn(data.target, data.obligation) ||
                ritual.abilityOnCooldownUntilTick > Find.TickManager.TicksGame ||
                ritual.obligationTargetFilter != null && !ritual.CanUseTarget(data.target, data.obligation).canUse ||
                data.organizer != null && ritual.targetFilter != null &&
                    !ritual.targetFilter.CanStart(data.organizer, data.target, out _)) return null;
        }
        else
        {
            var job = (LordJob_BestowingCeremony)data.organizer.GetLord().LordJob;
            if (job.target.GetLord() != null || !job.GetSpot().IsValid || job.target.royalty == null ||
                !old.Participants.Contains(job.target) || !LordJob_BestowingCeremony.TryGetUsableSpotAdjacentToBestower(job.bestower).IsValid ||
                !JobDriver_BestowingCeremony.AnalyzeThroneRoom(job.bestower, job.target)) return null;
        }

        if (old.ExtraRequiredPawnsForReading.Any(p => !Present(p))) return null;
        var current = Dialog_BeginRitual.CreateRitualRoleAssignments(ritual, data.target, map, null,
            old.ExtraRequiredPawnsForReading.Where(p => !old.Forced(p)).ToList(), old.ForcedRolesForReading, old.selectedPawn);
        foreach (var pawn in old.Participants)
        {
            if (!current.AllCandidatePawns.Contains(pawn) ||
                Factions.PlayerRelations.Active && !Factions.SendablePawns.Allowed(pawn, owner) ||
                pawn.GetLord() != null && (ritual != null || pawn != data.organizer)) return null;
        }

        foreach (var role in old.AllRolesForReading)
            foreach (var pawn in old.AssignedPawns(role))
            {
                if (!Present(pawn) || !current.AllCandidatePawns.Contains(pawn)) return null;
                if (role is RitualRoleConvertee && Factions.PlayerRelations.Active &&
                    (Factions.PlayerRelations.Player(Factions.IdeologyEquipment.Host(pawn)) &&
                     Factions.IdeologyEquipment.Host(pawn) != owner ||
                     !Factions.IdeologyEquipment.CanConvert(old.FirstAssignedPawn("moralist"), pawn))) return null;
                if (old.Forced(pawn))
                {
                    if (current.PawnNotAssignableReason(pawn, role) != null) return null;
                }
                else if (!current.TryAssign(pawn, role, out _)) return null;
            }
        foreach (var pawn in old.SpectatorsForReading)
            if (!Present(pawn) || !current.AllCandidatePawns.Contains(pawn) || !current.TryAssignSpectate(pawn)) return null;
        if (old.RoleChangeSelection is { } selection && (!selection.active || !Factions.ColonyIdeology.Allowed(selection, owner) ||
            !old.Participants.Any(pawn => old.RoleForPawn(pawn) is RitualRoleIdeoRoleChanger &&
                selection.RequirementsMet(pawn)))) return null;
        current.SetRoleChangeSelection(old.RoleChangeSelection);

        var dialog = new Dialog_BeginRitual(current, ritual, data.target, data.outcome) { map = map, obligation = data.obligation };
        return dialog.CanBegin ? current : null;
    }

    [SyncMethod]
    public void Start(int[] snapshot)
    {
        if (snapshot == null || !snapshot.SequenceEqual(Snapshot())) return;
        // Handle the same stuff as Dialog_BeginGravshipLaunch
        if (data.isGravshipRitual)
        {
            if (data.ritual.behavior is RitualBehaviorWorker_GravshipLaunch behavior)
            {
                behavior.forceVisitorsToLeave = data.forceVisitorsToLeave;
                behavior.boardColonyAnimals = data.boardColonyAnimals;
                behavior.boardColonyMechs = data.boardColonyMechs;
            }
            else Log.Error($"Gravship ritual is using an incorrect ritual behavior. Expected {nameof(RitualBehaviorWorker_GravshipLaunch)} (or its subtype), received: {(data.ritual.behavior?.GetType()).ToStringSafe()}");
        }

        var current = data.isGravshipRitual ? data.assignments : Revalidate();
        if (current != null && data.action?.Invoke(current) == true)
            Remove();
    }

    public void OpenWindow(bool sound = true)
    {
        if (!Visible) return;
        var dialog = new RitualBeginProxy(
            data.assignments,
            data.ritualLabel,
            data.ritual,
            data.target,
            map,
            data.action,
            data.organizer,
            data.obligation,
            null,
            data.confirmText,
            null,
            null,
            data.outcome,
            data.extraInfos,
            null
        );

        if (!sound)
            dialog.soundAppear = null;

        Find.WindowStack.Add(dialog);
    }

    public override void Sync(SyncWorker sync)
    {
        sync.Bind(ref owner);
        if (sync.isWriting)
        {
            sync.Write(data);
        }
        else
        {
            data = sync.Read<RitualData>();
            data.assignments.session = this;
        }
    }

    public override bool IsCurrentlyPausing(Map map) => data.isGravshipRitual && map == this.map;

    public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
    {
        if (!Visible) return null;
        return new FloatMenuOption("MpRitualSession".Translate(), () =>
        {
            SwitchToMapOrWorld(entry.map);
            OpenWindow();
        });
    }

    // This method is only really relevant (and used by) gravship ritual sessions
    [SyncMethod]
    public void SetGravshipRitualData(bool forceVisitorsToLeave, bool boardColonyAnimals, bool boardColonyMechs)
    {
        data.forceVisitorsToLeave = forceVisitorsToLeave;
        data.boardColonyAnimals = boardColonyAnimals;
        data.boardColonyMechs = boardColonyMechs;
    }
}
