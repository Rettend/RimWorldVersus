using System.Collections.Generic;
using System.Linq;
using Multiplayer.Client.Saving;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

public class ColonyOwnership(World world) : WorldComponent(world)
{
    List<SavedOwner> owners = new();
    public static ColonyOwnership Instance => Find.World.GetComponent<ColonyOwnership>();

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref owners, "versusColonyOwners", LookMode.Deep);
        owners ??= new List<SavedOwner>();
    }

    internal IEnumerable<string> PickedBy(ColonyKitDef kit) =>
        owners.Where(e => !e.retired && ColonyKits.Of(Find.FactionManager.GetById(e.factionId)) == kit)
            .Select(e => e.name);

    internal int JoinedTick(int factionId) => owners.Find(entry => entry.factionId == factionId)?.joinedTick ?? 0;

    internal void Set(int factionId, ColonyOwner owner, int? founded = null)
    {
        int joinedTick = founded ?? JoinedTick(factionId);
        owners.RemoveAll(entry => entry.factionId == factionId);
        owners.Add(new SavedOwner
        {
            factionId = factionId, name = owner.Name, steamId = owner.SteamId, retired = owner.Retired, joinedTick = joinedTick
        });
    }

    internal void Rename(int factionId, ColonyOwner owner, string previousName)
    {
        if (Multiplayer.GameComp.multifaction)
        {
            Set(factionId, owner);
            foreach (var start in Find.World.GetComponent<SharedMapFactionStarts>().starts)
                if (start.factionId == factionId && start.creatorName == previousName)
                    start.creatorName = owner.Name;
        }

        var faction = Find.FactionManager.GetById(factionId);
        if (faction?.Name == $"{previousName}'s faction")
            faction.Name = $"{owner.Name}'s faction";
    }

    internal bool Retired(int factionId) => owners.Any(entry => entry.factionId == factionId && entry.retired);

    internal System.Action Snapshot()
    {
        var before = owners.ToList();
        return () => owners = before;
    }

    internal List<int> SetFounder(Faction faction, ColonyOwner owner)
    {
        var previous = owners.Where(e => e.Owner.Matches(owner)).OrderBy(e => e.factionId).ToList();
        foreach (var entry in previous)
            Set(entry.factionId, entry.Owner with { Retired = true });
        Set(faction.loadID, owner, Multiplayer.AsyncWorldTime.worldTicks);
        return previous.Select(e => e.factionId).ToList();
    }

    private Dictionary<int, ColonyOwner> SavedOwners()
    {
        var saved = new Dictionary<int, ColonyOwner>();
        foreach (var entry in owners)
            saved.TryAdd(entry.factionId, entry.Owner);
        foreach (var start in Find.World.GetComponent<SharedMapFactionStarts>().starts)
            if (start.creatorName != null)
                saved.TryAdd(start.factionId, new ColonyOwner(start.creatorName, 0));
        return saved;
    }

    internal bool TryRenameHost(ColonyOwner host, string previousName) =>
        FactionOwnership.TryRenameHost(SavedOwners(), host, previousName, Rename);

    internal void InitializeHost(MultiplayerServer server, ColonyOwner host)
    {
        var saved = SavedOwners();
        foreach (var faction in Find.FactionManager.AllFactions.Where(f => f.IsPlayer && f != Multiplayer.WorldComp.spectatorFaction))
        {
            int id = faction.loadID;
            if (!saved.TryGetValue(id, out var owner))
                owner = id == server.worldData.hostFactionId ? host : new ColonyOwner("", 0);
            if (owner.Matches(host) && host.SteamId != 0)
                owner = host;
            Set(id, owner);
            server.factions.owners[id] = owner;
        }
    }

    internal bool NameTaken(string name, ColonyOwner founder) =>
        Find.FactionManager.AllFactions.Any(f => f.Name == name &&
            (!FactionElimination.IsEliminated(f, forRestart: true) || !owners.Any(e => e.factionId == f.loadID &&
                (e.Owner with { Retired = false }).Matches(founder))));

    internal bool OwnsColonyOn(ColonyOwner owner, Map map) =>
        owners.Any(entry => entry.Owner.Matches(owner) && Find.FactionManager.GetById(entry.factionId) is { } faction &&
            SharedMapFactionArrival.IsFactionMap(faction, map));

    internal bool HasLivingColony(ColonyOwner owner) =>
        owners.Any(entry => entry.Owner.Matches(owner) && Find.FactionManager.GetById(entry.factionId) is { } faction &&
            !FactionElimination.IsEliminated(faction, forRestart: true));

    internal static void ApplyLocalFaction()
    {
        var session = Multiplayer.session;
        if (session?.client?.State != ConnectionStateEnum.ClientPlaying || Multiplayer.IsReplay ||
            Current.ProgramState != ProgramState.Playing || Multiplayer.game == null ||
            LongEventHandler.currentEvent != null || Multiplayer.ExecutingCmds || TickPatch.Simulating)
            return;
        var faction = Find.FactionManager.GetById(session.myFactionId);
        if (faction == null)
            return;
        session.pendingFactionChange = false;
        if (faction != Multiplayer.RealPlayerFaction)
        {
            if (Find.Targeter?.IsTargeting == true) Find.Targeter.StopTargeting();
            if (Find.WorldTargeter?.IsTargeting == true) Find.WorldTargeter.StopTargeting();
            Find.DesignatorManager?.Deselect();
            Multiplayer.game.ChangeRealPlayerFaction(faction);
        }
    }

    public class SavedOwner : IExposable
    {
        public int factionId;
        public int joinedTick;
        public string name;
        public ulong steamId;
        public bool retired;
        public ColonyOwner Owner => new(name ?? "", steamId, retired);

        public void ExposeData()
        {
            Scribe_Values.Look(ref factionId, "factionId");
            Scribe_Values.Look(ref joinedTick, "joinedTick");
            Scribe_Values.Look(ref name, "name");
            Scribe_Custom.LookULong(ref steamId, "steamId");
            Scribe_Values.Look(ref retired, "retired");
        }
    }
}

sealed class ColonyCreation(ScheduledCommand command, ColonyOwner owner)
{
    internal static ColonyCreation Current { get; private set; }
    internal readonly ColonyOwner Owner = owner;
    internal readonly int MapId = command.mapId;
    internal bool deferred;
    bool complete;

    internal static void Execute(ScheduledCommand cmd, ByteReader data)
    {
        var creation = Current = new ColonyCreation(cmd, ColonyOwner.Read(data));
        try { SyncUtil.HandleCmd(data); }
        finally
        {
            Current = null;
            if (!creation.deferred && !creation.complete)
                creation.Finish(null);
        }
    }

    internal void Finish(Faction faction)
    {
        if (complete) return;
        complete = true;

        if (Multiplayer.IsReplay)
            return;
        var session = Multiplayer.session;
        int factionId = faction?.loadID ?? -1;
        OnMainThread.Enqueue(() =>
        {
            if (session != Multiplayer.session)
                return;
            if (Multiplayer.LocalServer != null || session.ConnectedToStandaloneServer)
                Multiplayer.Client.Send(new ClientFactionCreatedPacket(command.sequence, factionId));
            if (command.IsIssuedBySelf() && faction != null)
                session.retryColony = null;
        });
    }
}
