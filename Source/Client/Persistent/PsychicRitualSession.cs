using System.Linq;
using Multiplayer.API;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace Multiplayer.Client.Persistent;

public class PsychicRitualSession : SemiPersistentSession, ISessionWithCreationRestrictions, ITickingSession
{
    public Map map;
    public Faction owner;
    internal bool Visible => !Factions.PlayerRelations.Active || owner == Multiplayer.RealPlayerFaction;
    public PsychicRitualDef ritual;
    public PsychicRitualCandidatePool candidatePool;
    public MpPsychicRitualAssignments assignments;

    public override Map Map => map;

    public PsychicRitualSession(Map map) : base(map)
    {
        this.map = map;
    }

    public PsychicRitualSession(Map map, PsychicRitualDef ritual, PsychicRitualCandidatePool candidatePool, MpPsychicRitualAssignments assignments) : this(map)
    {
        owner = TickPatch.currentExecutingCmdFaction ?? Faction.OfPlayer;
        this.ritual = ritual;
        this.assignments = assignments;
        this.candidatePool = candidatePool;
        this.assignments.session = this;
    }

    public static void OpenOrCreateSession(PsychicRitualDef_InvocationCircle ritual, Thing target)
    {
        // We need Find.CurrentMap to match the map we're creating the session in
        var map = Find.CurrentMap;
        if (map != target.Map)
        {
            Log.Error($"Error opening/creating {nameof(PsychicRitualSession)} - current map ({Find.CurrentMap}) does not match ritual spot map ({target.Map}).");
            return;
        }

        var session = map.MpComp().sessionManager.GetFirstOfType<PsychicRitualSession>(s => s.Visible);
        if (session == null)
            CreateSession(ritual, target);
        else
            session.OpenWindow();
    }

    // Need CurrentMap for PsychicRitualDef.FindCandidatePool call
    [SyncMethod(SyncContext.CurrentMap)]
    public static void CreateSession(PsychicRitualDef_InvocationCircle ritual, Thing target)
    {
        var map = Find.CurrentMap;

        if (ritual == null || target?.Spawned != true || target.Map != map ||
            Factions.PlayerRelations.Active && !Factions.CommandTarget.Allowed(target, Faction.OfPlayer)) return;

        // Get role assignments and candidate pool
        var candidatePool = ritual.FindCandidatePool();
        var assignments = MpUtil.ShallowCopy(ritual.BuildRoleAssignments(target), new MpPsychicRitualAssignments());

        var manager = map.MpComp().sessionManager;
        var session = manager.GetOrAddSession(new PsychicRitualSession(map, ritual, candidatePool, assignments));

        if (TickPatch.currentExecutingCmdIssuedBySelf)
            session.OpenWindow();
    }

    [SyncMethod]
    public void Remove()
    {
        map.MpComp().sessionManager.RemoveSession(this);
    }

    private bool Available()
    {
        var target = assignments?.Target.Thing;
        return target is { Spawned: true } && target.Map == map &&
            (!Factions.PlayerRelations.Active || Factions.CommandTarget.Allowed(target, owner)) &&
            target.TryGetComp<CompPsychicRitualSpot>()?.GetLord() == null &&
            candidatePool?.AllCandidatePawns.All(p => p is { Spawned: true, Dead: false } && p.Map == map) == true;
    }

    public void Tick()
    {
        if (!Available()) Remove();
    }

    private PsychicRitualRoleAssignments Revalidate()
    {
        if (!Available() || !Find.PsychicRitualManager.CanInvoke(ritual, map) ||
            !ritual.IsValidTarget(assignments.Target, out _) ||
            assignments.Target.Thing.TryGetComp<CompPsychicRitualSpot>()?.Obstructed == true) return null;

        var pool = ritual.FindCandidatePool();
        var current = ritual.BuildRoleAssignments(assignments.Target);
        foreach (var pair in assignments.RoleAssignments)
            foreach (var pawn in pair.Value)
                if (pawn?.Spawned != true || pawn.Map != map || pawn.Dead ||
                    !pool.AllCandidatePawns.Contains(pawn) || pool.NonAssignablePawns.Contains(pawn) ||
                    Factions.PlayerRelations.Active && !Factions.SendablePawns.Allowed(pawn, owner) ||
                    !current.TryAssign(pawn, pair.Key, out _)) return null;

        using (Rand.Block(Gen.HashCombineInt(SessionId, map.uniqueID)))
            ritual.InitializeCast(map);
        return current.BlockingIssues().Any() || ritual.BlockingIssues(current, map).Any() ? null : current;
    }

    [SyncMethod]
    public void Start()
    {
        var current = Revalidate();
        Remove();
        if (current == null) return;
        ritual.MakeNewLord(current);
        Find.PsychicRitualManager.RegisterCooldown(ritual);
    }

    public void OpenWindow(bool sound = true)
    {
        if (!Visible) return;
        var dialog = new PsychicRitualBeginProxy(
            ritual,
            candidatePool,
            assignments,
            map);

        if (!sound)
            dialog.soundAppear = null;

        Find.WindowStack.Add(dialog);
    }

    public override void Sync(SyncWorker sync)
    {
        sync.Bind(ref owner);
        sync.Bind(ref ritual);
        sync.Bind(ref candidatePool);

        SyncType assignmentsType = typeof(MpPsychicRitualAssignments);
        assignmentsType.expose = true;
        sync.Bind(ref assignments, assignmentsType);
        assignments.session = this;
    }

    public override bool IsCurrentlyPausing(Map map) => false;

    public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
    {
        if (!Visible) return null;
        return new FloatMenuOption("MpPsychicRitualSession".Translate(), () =>
        {
            SwitchToMapOrWorld(entry.map);
            OpenWindow();
        });
    }

    public bool CanExistWith(Session other) => other is not PsychicRitualSession psychic || psychic.owner != owner;
}

public class MpPsychicRitualAssignments : PsychicRitualRoleAssignments, Factions.IColonyCommand
{
    Faction Factions.IColonyCommand.Owner => session?.owner;
    public PsychicRitualSession session;
}
