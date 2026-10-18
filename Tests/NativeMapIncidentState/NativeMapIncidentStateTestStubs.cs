using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;

// Managed fixtures for the production state-selection/routing code. These are
// not replacements for native Scribe or a two-client game regression.
namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarmonyPatch : Attribute
    {
        public HarmonyPatch(Type type, string name) { }
    }
}

namespace RimWorld
{
    public interface IIncidentTarget;
    public sealed class FactionDef { public bool isPlayer = true; }
    public sealed class Faction
    {
        public int loadID;
        public FactionDef def = new();
        public bool IsPlayer => def.isPlayer;
        public static Faction OfPlayer => Verse.Find.FactionManager.ofPlayer;
    }

    public sealed class StoryState(IIncidentTarget target) : Verse.IExposable
    {
        public IIncidentTarget Target => target;
        public Dictionary<string, int> lastFireTicks = new();
        public void ExposeData() { }
    }

    public sealed class DamageWatcher : Verse.IExposable
    {
        public float DamageTakenEver;
        public int nativeCalls;
        public void Notify_DamageTaken(Verse.Thing damagee, float amount)
        {
            // Simulate the Harmony dispatch; the production prefix deliberately
            // calls the native method again with a guarded re-entry.
            if (!NativeFactionDamageTaken.Prefix(this, damagee, amount)) return;
            nativeCalls++;
            if (damagee.Faction == Faction.OfPlayer) DamageTakenEver += amount;
        }
        public void ExposeData() { }
    }

    public sealed class WealthWatcher(Verse.Map map)
    {
        public Verse.Map map = map;
    }

    public sealed class IncidentParms { public IIncidentTarget target; }
    public sealed class IncidentWorker
    {
        public int lastCheckCanRunTick;
        public bool lastCanRunResult;
        public bool CanFireNow(IncidentParms parms) => true;
    }
    public sealed class Quest { public List<QuestTarget> QuestLookTargets = new(); }
    public sealed class QuestTarget
    {
        public bool HasWorldObject;
        public RimWorld.Planet.Settlement WorldObject;
    }
}

namespace RimWorld.Planet
{
    public sealed class Settlement { public Faction Faction; }
}

namespace Verse
{
    public interface IExposable { void ExposeData(); }
    public sealed class Thing { public Faction Faction; }
    public sealed class FactionManager
    {
        public Faction ofPlayer;
        public Faction OfPlayer => ofPlayer;
        public Dictionary<int, Faction> factions = new();
        public Faction GetById(int id) => factions.GetValueOrDefault(id);
    }
    public static class Find { public static FactionManager FactionManager = new(); }

    public sealed class Map : IIncidentTarget
    {
        public Faction ParentFaction;
        public MultiplayerMapComp comp;
        public AsyncTimeComp asyncTime;
        public DesignationManager designationManager;
        public AreaManager areaManager;
        public ZoneManager zoneManager;
        public PlanManager planManager;
        public StoryState storyState;
        public DamageWatcher damageWatcher;
        public WealthWatcher wealthWatcher;
        public HaulDestinationManager haulDestinationManager;
        public ListerHaulables listerHaulables;
        public ResourceCounter resourceCounter;
        public ListerFilthInHomeArea listerFilthInHomeArea;
        public ListerMergeables listerMergeables;
    }
    public class Manager(Map map) : IExposable
    {
        public Map map = map;
        public void ExposeData() { }
    }
    public sealed class DesignationManager(Map map) : Manager(map);
    public sealed class AreaManager(Map map) : Manager(map);
    public sealed class ZoneManager(Map map) : Manager(map);
    public sealed class PlanManager(Map map) : Manager(map);
    public sealed class HaulDestinationManager(Map map) : Manager(map);
    public sealed class ListerHaulables(Map map) : Manager(map);
    public sealed class ResourceCounter(Map map) : Manager(map);
    public sealed class ListerFilthInHomeArea(Map map) : Manager(map);
    public sealed class ListerMergeables(Map map) : Manager(map);

    public enum LoadSaveMode { Inactive, Saving, LoadingVars, ResolvingCrossRefs, PostLoadInit }
    public static class Scribe
    {
        public static LoadSaveMode mode;
        public static Dictionary<string, object> nodes = new();
    }
    public static class Scribe_Deep
    {
        public static void Look<T>(ref T value, string name, params object[] args) where T : class
        {
            if (Scribe.mode == LoadSaveMode.Saving) Scribe.nodes[name] = value;
            if (Scribe.mode == LoadSaveMode.LoadingVars) value = Scribe.nodes.GetValueOrDefault(name) as T;
        }
    }
    public static class Scribe_Values
    {
        public static void Look(ref int value, string name)
        {
            if (Scribe.mode == LoadSaveMode.Saving) Scribe.nodes[name] = value;
            if (Scribe.mode == LoadSaveMode.LoadingVars) value = (int)Scribe.nodes.GetValueOrDefault(name, 0);
        }
    }
}

namespace Multiplayer.Client
{
    public static class Multiplayer
    {
        public static object Client = new();
        public static MultiplayerGame game = new();
        public static WorldComp WorldComp = new();
    }
    public sealed class MultiplayerGame { public List<MultiplayerMapComp> mapComps = new(); }
    public sealed class WorldComp
    {
        public Faction active;
        public void SetFaction(Faction faction) => active = faction;
    }
    public sealed class MultiplayerMapComp(Verse.Map map)
    {
        public Verse.Map map = map;
        public SortedDictionary<int, FactionMapData> factionData = new();
        public void SetFaction(Faction faction)
        {
            if (factionData.TryGetValue(faction.loadID, out var data)) SetFactionData(data);
        }
        public void SetFactionData(FactionMapData data)
        {
            map.designationManager = data.designationManager;
            map.areaManager = data.areaManager;
            map.zoneManager = data.zoneManager;
            map.planManager = data.planManager;
            map.storyState = data.storyState;
            map.damageWatcher = data.damageWatcher;
            map.wealthWatcher = data.wealthWatcher;
            map.haulDestinationManager = data.haulDestinationManager;
            map.listerHaulables = data.listerHaulables;
            map.resourceCounter = data.resourceCounter;
            map.listerFilthInHomeArea = data.listerFilthInHomeArea;
            map.listerMergeables = data.listerMergeables;
        }
    }
    public static class Extensions
    {
        public static MultiplayerMapComp MpComp(this Verse.Map map) => map.comp;
        public static AsyncTimeComp AsyncTime(this Verse.Map map) => map.asyncTime;
    }
    public static class ExposeActor { public static void OnPostInit(Action action) { } }

    public sealed class AsyncTimeComp(Verse.Map map)
    {
        public static Verse.Map tickingMap;
        public static int clock;
        public int mapTicks;
        public int preCalls;
        public Faction lastReceivingFaction;
        private Stack<int> clocks = new();
        public void PreContext(Faction receivingFaction = null)
        {
            lastReceivingFaction = receivingFaction;
            map.PushFaction(receivingFaction ?? map.ParentFaction, force: true);
            clocks.Push(clock);
            clock = mapTicks;
            preCalls++;
        }
        public void PostContext()
        {
            clock = clocks.Pop();
            map.PopFaction();
        }
    }
}

namespace Multiplayer.Client.AsyncTime
{
    public static class AsyncWorldTimeComp { public static bool tickingWorld; }
}

namespace Multiplayer.Client.Factions
{
    public static class SharedMapIncidentContext
    {
        public static Faction receiving;
        public static Faction ReceivingFaction(Verse.Map map) => receiving;
    }
}
