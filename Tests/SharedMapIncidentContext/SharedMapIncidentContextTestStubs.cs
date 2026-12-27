// Managed fixtures run the production scopes and Harmony patches, but not the
// RimWorld engine. The existing NPC push/pop ordering is reproduced below.
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

internal static class Fixture
{
    internal static Action<IncidentWorker, IncidentParms> Incident;
    internal static Action<Lord, string> LordAction;
    internal static Action<Pawn, string> PawnAction;
    internal static bool ThrowOnMapSet;
    internal static bool ThrowOnWorldSet;
}

namespace RimWorld
{
    public sealed class FactionDef { public bool isPlayer; }
    public sealed class Faction
    {
        public static Faction OfPlayer => Find.FactionManager.OfPlayer;
        public static Faction OfPlayerSilentFail => Find.FactionManager.ofPlayer;
        public FactionDef def = new();
        public bool IsPlayer => def.isPlayer;
        public bool defeated;
        public int loadID;
    }
    public sealed class FactionManager
    {
        public Faction ofPlayer;
        public Faction OfPlayer => ofPlayer;
        public List<Faction> factions = [];
        public int lookups;
        public Faction GetById(int id)
        {
            lookups++;
            for (int i = 0; i < factions.Count; i++)
                if (factions[i].loadID == id) return factions[i];
            return null;
        }
    }
    public class LordJob_Ritual
    {
        public Verse.AI.Group.Lord lord;
        [MethodImpl(MethodImplOptions.NoInlining)] public virtual void ApplyOutcome() => Fixture.LordAction?.Invoke(lord, nameof(ApplyOutcome));
    }
    public sealed class LordJob_BestowingCeremony : LordJob_Ritual { public Verse.Pawn target; }
    public sealed class IncidentDef { }
    public static class IncidentDefOf
    {
        public static readonly IncidentDef VisitorGroup = new();
        public static readonly IncidentDef TraderCaravanArrival = new();
        public static readonly IncidentDef RaidEnemy = new();
    }
    public sealed class IncidentParms { public object target; public Faction faction; }
    public class IncidentWorker
    {
        public IncidentDef def;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool TryExecute(IncidentParms parms) => TryExecuteWorker(parms);
        protected virtual bool TryExecuteWorker(IncidentParms parms) => false;
    }
    public sealed class IncidentWorker_VisitorGroup : IncidentWorker
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        protected override bool TryExecuteWorker(IncidentParms parms) { Fixture.Incident?.Invoke(this, parms); return true; }
    }
    public sealed class IncidentWorker_TraderCaravanArrival : IncidentWorker
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        protected override bool TryExecuteWorker(IncidentParms parms) { Fixture.Incident?.Invoke(this, parms); return true; }
    }
    public sealed class IncidentWorker_RaidEnemy : IncidentWorker
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        protected override bool TryExecuteWorker(IncidentParms parms) { Fixture.Incident?.Invoke(this, parms); return true; }
    }
}

namespace RimWorld.Planet
{
    public class MapParent
    {
        public WorldObjectDef def = new();
        public Faction Faction;
    }
    public sealed class WorldObjectDef { public bool canBePlayerHome = true; }
    public sealed class Settlement : MapParent { }
}

namespace Verse
{
    public sealed class MapInfo { public RimWorld.Planet.MapParent parent; }
    public sealed class Map
    {
        public MapInfo info = new();
        public bool Disposed;
        public bool IsPocketMap;
        public int uniqueID;
        public object designationManager;
        public object wealthWatcher;
        public object damageWatcher;
        public object storyState;
        public Multiplayer.Client.MultiplayerMapComp multiplayer;
        public LordManager lordManager;
    }
    public sealed class World
    {
        public Multiplayer.Client.Factions.SharedMapFactionStarts starts = new();
        public int startReads;
        public T GetComponent<T>() where T : class { startReads++; return starts as T; }
    }
    public sealed class Game { public List<Map> Maps = []; public object storyteller; }
    public static class Current { public static Game Game = new(); }
    public static class Find
    {
        public static List<Map> Maps => Current.Game?.Maps;
        public static World World = new();
        public static FactionManager FactionManager = new();
    }
    public sealed class Pawn
    {
        public Faction Faction;
        public Map Map;
        public bool Spawned = true;
        public Lord lord;
        [MethodImpl(MethodImplOptions.NoInlining)] public void Tick() => Fixture.PawnAction?.Invoke(this, nameof(Tick));
        [MethodImpl(MethodImplOptions.NoInlining)] public void TickInterval(int delta) => Fixture.PawnAction?.Invoke(this, nameof(TickInterval));
        [MethodImpl(MethodImplOptions.NoInlining)] public void TickRare() => Fixture.PawnAction?.Invoke(this, nameof(TickRare));
    }
    public enum LoadSaveMode { Inactive, Saving, LoadingVars, ResolvingCrossRefs, PostLoadInit }
    public static class Scribe
    {
        public static LoadSaveMode mode;
        public static Dictionary<string, int> node = [];
    }
    public static class Scribe_References
    {
        public static void Look(ref Faction faction, string label)
        {
            if (Scribe.mode == LoadSaveMode.Saving) Scribe.node[label] = faction?.loadID ?? -1;
            if (Scribe.mode == LoadSaveMode.LoadingVars) faction = null;
            if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs)
                faction = Scribe.node.TryGetValue(label, out int id) ? Find.FactionManager.GetById(id) : null;
        }
    }
}

namespace Verse.AI.Group
{
    public sealed class Lord
    {
        public Faction faction;
        public object LordJob;
        public LordManager lordManager;
        public Map Map => lordManager.map;
        public List<Pawn> ownedPawns = [];
        [MethodImpl(MethodImplOptions.NoInlining)] public void LordTick() => Fixture.LordAction?.Invoke(this, nameof(LordTick));
        [MethodImpl(MethodImplOptions.NoInlining)] public void ReceiveMemo(string memo) => CheckTransitionOnSignal();
        [MethodImpl(MethodImplOptions.NoInlining)] private void CheckTransitionOnSignal() => Fixture.LordAction?.Invoke(this, nameof(CheckTransitionOnSignal));
        [MethodImpl(MethodImplOptions.NoInlining)] public void GotoToil() => Fixture.LordAction?.Invoke(this, nameof(GotoToil));
        [MethodImpl(MethodImplOptions.NoInlining)] public void SetJob() => Fixture.LordAction?.Invoke(this, nameof(SetJob));
        [MethodImpl(MethodImplOptions.NoInlining)] public void Cleanup() => Fixture.LordAction?.Invoke(this, nameof(Cleanup));
        [MethodImpl(MethodImplOptions.NoInlining)] public void Notify_SignalReceived() => Fixture.LordAction?.Invoke(this, nameof(Notify_SignalReceived));
        [MethodImpl(MethodImplOptions.NoInlining)] public void Notify_PawnDamaged() => Fixture.LordAction?.Invoke(this, nameof(Notify_PawnDamaged));
        [MethodImpl(MethodImplOptions.NoInlining)] public void ExposeData()
        {
            // Native Lord.faction remains the source and is serialized separately.
            Scribe_References.Look(ref faction, "faction");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) SetJob();
        }
    }
    public sealed class LordManager(Map map)
    {
        public Map map = map;
        public List<Lord> lords = [];
        [MethodImpl(MethodImplOptions.NoInlining)] public void AddLord(Lord newLord) { lords.Add(newLord); newLord.lordManager = this; }
    }
}

namespace Verse.AI
{
    public sealed class Pawn_JobTracker(Pawn pawn)
    {
        public Pawn pawn = pawn;
        [MethodImpl(MethodImplOptions.NoInlining)] public void StartJob() => Fixture.PawnAction?.Invoke(pawn, nameof(StartJob));
        [MethodImpl(MethodImplOptions.NoInlining)] public void EndCurrentJob() => Fixture.PawnAction?.Invoke(pawn, nameof(EndCurrentJob));
        [MethodImpl(MethodImplOptions.NoInlining)] public void CheckForJobOverride() => Fixture.PawnAction?.Invoke(pawn, nameof(CheckForJobOverride));
        [MethodImpl(MethodImplOptions.NoInlining)] public void JobTrackerTick() => Fixture.PawnAction?.Invoke(pawn, nameof(JobTrackerTick));
        [MethodImpl(MethodImplOptions.NoInlining)] public void JobTrackerTickInterval(int delta) => Fixture.PawnAction?.Invoke(pawn, nameof(JobTrackerTickInterval));
        [MethodImpl(MethodImplOptions.NoInlining)] public void DetermineNextJob() => Fixture.PawnAction?.Invoke(pawn, nameof(DetermineNextJob));
        [MethodImpl(MethodImplOptions.NoInlining)] public void DetermineNextConstantThinkTreeJob() => Fixture.PawnAction?.Invoke(pawn, nameof(DetermineNextConstantThinkTreeJob));
    }
}

namespace Multiplayer.Client
{
    public static class Multiplayer
    {
        public static object Client = new();
        public static MultiplayerGame game = new();
        public static WorldComp WorldComp => game.worldComp;
        public static Faction RealPlayerFaction;
    }
    public sealed class MultiplayerGame
    {
        public GameComp gameComp = new();
        public WorldComp worldComp = new();
    }
    public sealed class GameComp { public bool multifaction = true; }
    public sealed class WorldComp
    {
        public Faction spectatorFaction;
        public SortedDictionary<int, FactionWorldData> factionData = [];
        public void SetFaction(Faction faction)
        {
            if (Fixture.ThrowOnWorldSet) { Fixture.ThrowOnWorldSet = false; throw new InvalidOperationException("world setter fixture"); }
            if (factionData.TryGetValue(faction.loadID, out var data)) Current.Game.storyteller = data.storyteller;
        }
    }
    public sealed class FactionWorldData { public object storyteller = new(); }
    public sealed class FactionMapData
    {
        public object designationManager = new();
        public object wealthWatcher = new();
        public object damageWatcher = new();
        public object storyState = new();
    }
    public sealed class MultiplayerMapComp(Map map)
    {
        public SortedDictionary<int, FactionMapData> factionData = [];
        public void SetFaction(Faction faction)
        {
            if (Fixture.ThrowOnMapSet) { Fixture.ThrowOnMapSet = false; throw new InvalidOperationException("map setter fixture"); }
            if (!factionData.TryGetValue(faction.loadID, out var data)) return;
            map.designationManager = data.designationManager;
            map.wealthWatcher = data.wealthWatcher;
            map.damageWatcher = data.damageWatcher;
            map.storyState = data.storyState;
        }
    }
}

namespace Multiplayer.Client.Factions
{
    public sealed class SharedMapFactionStarts { public List<SharedMapFactionStart> starts = []; }
    public sealed class SharedMapFactionStart { public int factionId; public int mapId; }
    public static class FactionExtensions
    {
        public static MultiplayerMapComp MpComp(this Map map) => map.multiplayer;
        public static void PushFaction(this Map map, Faction faction, bool force = false)
        {
            var changed = FactionContext.Push(faction, force);
            if (changed == null) return;
            map?.MpComp()?.SetFaction(changed);
        }
        public static void PopFaction(this Map map)
        {
            var changed = FactionContext.Pop();
            if (changed == null) return;
            map?.MpComp()?.SetFaction(changed);
        }
    }
}

[HarmonyPatch]
internal static class ExistingPawnFactionFixturePatch
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() => SharedMapIncidentContextPawnPatch.TargetMethods();
    [HarmonyPriority(Multiplayer.Client.MpPriority.MpFirst)]
    static void Prefix(Pawn __instance) => __instance.Map.PushFaction(__instance.Faction);
    [HarmonyPriority(Multiplayer.Client.MpPriority.MpLast)]
    static void Finalizer(Pawn __instance) => __instance.Map.PopFaction();
}

[HarmonyPatch]
internal static class ExistingJobFactionFixturePatch
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() => SharedMapIncidentContextJobPatch.TargetMethods().Where(method =>
        method.Name is "StartJob" or "EndCurrentJob" or "CheckForJobOverride");
    static void Prefix(Pawn_JobTracker __instance) => __instance.pawn.Map.PushFaction(__instance.pawn.Faction);
    static void Finalizer(Pawn_JobTracker __instance) => __instance.pawn.Map.PopFaction();
}
