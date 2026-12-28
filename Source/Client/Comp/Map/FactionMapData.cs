using System.Collections.Generic;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client;

// Per-faction storage for RimWorld managers
public class FactionMapData : IExposable
{
    public Map map;
    public int factionId;

    // Saved
    public DesignationManager designationManager;
    public AreaManager areaManager;
    public ZoneManager zoneManager;
    public PlanManager planManager;
    public StoryState storyState;
    public DamageWatcher damageWatcher;

    internal List<IntVec3> tempRoofCells = new();
    internal List<IntVec3> tempBuildRoofCells = new();

    internal int cleaningAreaId = -1;
    internal ModCompat.QualityRules qualityRules;

    internal void ExposeModData()
    {
        if (ModCompat.QualityBuilder.Active)
            Scribe_Deep.Look(ref qualityRules, "mpQualityBuilder");
        if (Scribe.mode != LoadSaveMode.Saving || cleaningAreaId != -1)
            Scribe_Values.Look(ref cleaningAreaId, "mpCleaningArea", -1);
        if (Scribe.mode == LoadSaveMode.Saving && tempRoofCells.Count == 0 && tempBuildRoofCells.Count == 0) return;
        Scribe_Collections.Look(ref tempRoofCells, "mpTempRoofCells", LookMode.Value);
        Scribe_Collections.Look(ref tempBuildRoofCells, "mpTempBuildRoofCells", LookMode.Value);
        tempRoofCells ??= new();
        tempBuildRoofCells ??= new();
    }

    internal FactionMapData[] allies = [];
    internal Faction colony;
    internal CustomFactionMapData permissions;
    internal readonly Dictionary<SlotGroup, List<IntVec3>> clipped = new();

    // Not saved
    public HaulDestinationManager haulDestinationManager;
    public ListerHaulables listerHaulables;
    public ResourceCounter resourceCounter;
    public ListerFilthInHomeArea listerFilthInHomeArea;
    public ListerMergeables listerMergeables;
    public WealthWatcher wealthWatcher;
    public DangerWatcher dangerWatcher;

    private FactionMapData() { }

    // Loading ctor
    public FactionMapData(Map map)
    {
        this.map = map;

        haulDestinationManager = new HaulDestinationManager(map);
        listerHaulables = new ListerHaulables(map);
        resourceCounter = new ResourceCounter(map);
        listerFilthInHomeArea = new ListerFilthInHomeArea(map);
        listerMergeables = new ListerMergeables(map);
        wealthWatcher = new WealthWatcher(map);
        dangerWatcher = new DangerWatcher(map);
    }

    private FactionMapData(int factionId, Map map) : this(map)
    {
        this.factionId = factionId;

        designationManager = new DesignationManager(map);
        areaManager = new AreaManager(map);
        zoneManager = new ZoneManager(map);
        planManager = new PlanManager(map);
        storyState = new StoryState(map);
        damageWatcher = new DamageWatcher();
    }

    public void ExposeData()
    {
        ExposeActor.OnPostInit(() => map.PushFaction(factionId));

        Scribe_Values.Look(ref factionId, "factionId");
        Scribe_Deep.Look(ref designationManager, "designationManager", map);
        Scribe_Deep.Look(ref areaManager, "areaManager", map);
        Scribe_Deep.Look(ref zoneManager, "zoneManager", map);
        Scribe_Deep.Look(ref planManager, "planManager", map);
        Scribe_Deep.Look(ref storyState, "storyState", map);
        Scribe_Deep.Look(ref damageWatcher, "damageWatcher");
        ExposeModData();

        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            designationManager ??= new DesignationManager(map);
            areaManager ??= new AreaManager(map);
            zoneManager ??= new ZoneManager(map);
            planManager ??= new PlanManager(map);
            storyState ??= new StoryState(map);
            damageWatcher ??= new DamageWatcher();
            NativeMapIncidentState.RegisterManagers(this);
        }

        ExposeActor.OnPostInit(() => map.PopFaction());
    }

    public static FactionMapData New(int factionId, Map map)
    {
        var data = new FactionMapData(factionId, map);
        NativeMapIncidentState.RegisterManagers(data);
        return data;
    }

    public static FactionMapData NewFromMap(Map map, int factionId)
    {
        var data = new FactionMapData(map)
        {
            factionId = factionId,

            designationManager = map.designationManager,
            areaManager = map.areaManager,
            zoneManager = map.zoneManager,
            planManager = map.planManager,
            storyState = map.storyState,
            damageWatcher = map.damageWatcher,

            haulDestinationManager = map.haulDestinationManager,
            listerHaulables = map.listerHaulables,
            resourceCounter = map.resourceCounter,
            listerFilthInHomeArea = map.listerFilthInHomeArea,
            listerMergeables = map.listerMergeables,
            wealthWatcher = map.wealthWatcher,
            dangerWatcher = map.dangerWatcher,
        };
        NativeMapIncidentState.RegisterManagers(data);
        return data;
    }
}
