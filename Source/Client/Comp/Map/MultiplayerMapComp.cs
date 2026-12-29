using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Persistent;
using Multiplayer.Client.Saving;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client
{
    public class MultiplayerMapComp : IExposable, IHasSessionData
    {
        public static bool tickingFactions;

        public Map map;

        // SortedDictionary to ensure determinism
        CustomFactionMapData[] permissions = [];
        internal CustomFactionMapData[] Permissions
        {
            get
            {
                if (permissions.Length != customFactionData.Count)
                {
                    permissions = new CustomFactionMapData[customFactionData.Count];
                    customFactionData.Values.CopyTo(permissions, 0);
                }
                return permissions;
            }
        }

        internal void InvalidateResidents()
        {
            permissions = [];
            residents = [];
            selected = null;
        }

        internal readonly ConstructionMaterials constructionMaterials = new();
        internal FactionMapData selected;
        FactionMapData[] residents = [];
        internal FactionMapData[] Residents
        {
            get
            {
                if (residents.Length != factionData.Count)
                {
                    residents = new FactionMapData[factionData.Count];
                    factionData.Values.CopyTo(residents, 0);
                }
                return residents;
            }
        }

        public SortedDictionary<int, FactionMapData> factionData = new();
        public SortedDictionary<int, CustomFactionMapData> customFactionData = new();
        internal readonly ColonyMapView colonyView = new();

        public SessionManager sessionManager;
        public List<PersistentDialog> mapDialogs = new();
        public int autosaveCounter;

        // Older saves have only the native map's singleton incident history.
        private bool factionIncidentState = true;

        internal TerrainOwnership terrainOwnership;

        // for SaveCompression
        public List<Thing> tempLoadedThings;

        public MultiplayerMapComp(Map map)
        {
            this.map = map;
            sessionManager = new(map);
        }

        public CaravanFormingSession CreateCaravanFormingSession(Faction faction, bool reform, Action onClosed, bool mapAboutToBeRemoved, IntVec3? meetingSpot = null)
        {
            if (reform && !mapAboutToBeRemoved && !CaravanFormingSession.CanReform(map, faction)) return null;
            var caravanForming = sessionManager.GetFirstOfType<CaravanFormingSession>(s => s.faction == faction);
            if (caravanForming == null)
            {
                caravanForming = new CaravanFormingSession(faction, map, reform, onClosed, mapAboutToBeRemoved, meetingSpot);
                if (!sessionManager.AddSession(caravanForming))
                {
                    // Shouldn't happen if the session doesn't exist already, show an error just in case
                    Log.Error($"Failed trying to created a session of type {nameof(CaravanFormingSession)} - prior session did not exist and creating session failed.");
                    return null;
                }
            }
            return caravanForming;
        }

        public TransporterLoading CreateTransporterLoadingSession(Faction faction, List<CompTransporter> transporters)
        {
            var transporterLoading = sessionManager.GetFirstOfType<TransporterLoading>(s => s.faction == faction);
            if (transporterLoading == null)
            {
                transporterLoading = new TransporterLoading(faction, map, transporters);
                if (!sessionManager.AddSession(transporterLoading))
                {
                    // Shouldn't happen if the session doesn't exist already, show an error just in case
                    Log.Error($"Failed trying to created a session of type {nameof(TransporterLoading)} - prior session did not exist and creating session failed.");
                    return null;
                }
            }
            return transporterLoading;
        }

        public RitualSession CreateRitualSession(RitualData data, Faction owner)
        {
            var ritualSession = sessionManager.GetFirstOfType<RitualSession>(s => s.owner == owner);
            if (ritualSession == null)
            {
                ritualSession = new RitualSession(map, data, owner);
                if (!sessionManager.AddSession(ritualSession))
                {
                    // Shouldn't happen if the session doesn't exist already, show an error just in case
                    Log.Error($"Failed trying to created a session of type {nameof(RitualSession)} - prior session did not exist and creating session failed.");
                    return null;
                }
            }
            return ritualSession;
        }

        public GravshipTravelSession CreateGravshipTravelSession()
        {
            GravshipTravelSession gravShipTravelSession = sessionManager.GetFirstOfType<GravshipTravelSession>();
            if (gravShipTravelSession == null)
            {
                gravShipTravelSession = new GravshipTravelSession(map);
                if (!sessionManager.AddSession(gravShipTravelSession))
                {
                    // Shouldn't happen if the session doesn't exist already, show an error just in case
                    Log.Error($"Failed trying to created a session of type {nameof(GravshipTravelSession)} - prior session did not exist and creating session failed.");
                    return null;
                }
            }
            return gravShipTravelSession;
        }

        public void DoTick()
        {
            autosaveCounter++;
            bool checkWork = Find.TickManager.TicksGame % 60 == 0;
            if (checkWork) AlliedBills.CleanBindings(map);

            tickingFactions = true;

            try
            {
                foreach (var data in factionData)
                {
                    int depth = FactionContext.stack.Count;
                    try
                    {
                        map.PushFaction(data.Key);
                        data.Value.listerHaulables.ListerHaulablesTick();
                        data.Value.resourceCounter.ResourceCounterTick();
                        if (checkWork) AlliedFishing.Tick(data.Value.zoneManager);
                    }
                    finally
                    {
                        while (FactionContext.stack.Count > depth)
                            map.PopFaction();
                    }
                }
            }
            finally
            {
                tickingFactions = false;
            }
        }

        public void SetFaction(Faction faction)
        {
            if (!factionData.TryGetValue(faction.loadID, out FactionMapData data))
                return;

            SetFactionData(data);
        }

        internal void SetFactionData(FactionMapData data)
        {
            selected = data;
            map.designationManager = data.designationManager;
            map.areaManager = data.areaManager;
            map.zoneManager = data.zoneManager;
            map.planManager = data.planManager;
            map.storyState = data.storyState;
            map.damageWatcher = data.damageWatcher;
            map.wealthWatcher = data.wealthWatcher;
            map.dangerWatcher = data.dangerWatcher;

            map.haulDestinationManager = data.haulDestinationManager;
            map.listerHaulables = data.listerHaulables;
            map.resourceCounter = data.resourceCounter;
            map.listerFilthInHomeArea = data.listerFilthInHomeArea;
            map.listerMergeables = data.listerMergeables;
        }

        public CustomFactionMapData GetCurrentCustomFactionData()
        {
            return customFactionData[Faction.OfPlayer.loadID];
        }

        public CustomFactionMapData GetCustomFactionData(Faction faction)
        {
            return customFactionData[faction.loadID];
        }

        public void Notify_ThingDespawned(Thing t)
        {
            foreach (var data in Permissions)
                data.SetAllowed(t, false);
        }

        internal bool heldItemOwners = true;
        internal bool itemOwners = true;
        internal bool sharedItems = true;

        public void ExposeData()
        {
            Scribe_Values.Look(ref heldItemOwners, "heldItemOwners", false, true);
            Scribe_Values.Look(ref itemOwners, "itemOwners", false, true);
            Scribe_Values.Look(ref sharedItems, "sharedItems", false, true);
            // Data marker
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                bool isPlayerHome = map.IsPlayerHome;
                Scribe_Values.Look(ref isPlayerHome, "isPlayerHome", false, true);
            }

            sessionManager.ExposeSessions();

            Scribe_Collections.Look(ref mapDialogs, "mapDialogs", LookMode.Deep, map);
            if (Scribe.mode == LoadSaveMode.LoadingVars && mapDialogs == null)
                mapDialogs = new List<PersistentDialog>();

            ExposeFactionData();
            ExposeCustomFactionData();

            // Do not create empty ledgers (including with zero-value floor mods),
            // but retain saved attribution when such a mod is temporarily enabled.
            if (Scribe.mode != LoadSaveMode.Saving || terrainOwnership?.Count > 0)
                Scribe_Deep.Look(ref terrainOwnership, "terrainOwnership");
        }

        public int currentFactionId;

        private void ExposeFactionData()
        {
            Scribe_Values.Look(ref factionIncidentState, "factionIncidentState", false, true);

            if (Scribe.mode == LoadSaveMode.Saving)
            {
                int currentFactionId = GetFactionId(map.zoneManager);
                Scribe_Custom.LookValue(currentFactionId, "currentFactionId");

                var savedFactionData = new SortedDictionary<int, FactionMapData>(factionData);
                savedFactionData.Remove(currentFactionId);
                factionData[currentFactionId].ExposeModData();
                Scribe_Custom.LookValueDeep(ref savedFactionData, "factionMapData", map);
            }
            else
            {
                // The faction whose data is currently set
                Scribe_Values.Look(ref currentFactionId, "currentFactionId");

                Scribe_Custom.LookValueDeep(ref factionData, "factionMapData", map);
                factionData ??= new SortedDictionary<int, FactionMapData>();
            }

            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                selected = factionData[currentFactionId] = FactionMapData.NewFromMap(map, currentFactionId);
                factionData[currentFactionId].ExposeModData();
                // During deep load this comp is not in game.mapComps yet, so
                // faction nodes cannot resolve it through map.MpComp().
                NativeMapIncidentState.RegisterMapManagers(this);
            }

            if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs && !factionIncidentState)
            {
                // ParentFaction is a reference: wait until cross references have
                // resolved, but move the singleton before StoryState.PostLoadInit.
                // The saved UI faction is not necessarily the settlement owner.
                NativeMapIncidentState.RestoreLegacyOwner(this, currentFactionId);
                factionIncidentState = true;
            }
        }

        private void ExposeCustomFactionData()
        {
            Scribe_Custom.LookValueDeep(ref customFactionData, "customFactionMapData", map);
            customFactionData ??= new SortedDictionary<int, CustomFactionMapData>();
            permissions = [];
        }

        public void WriteSessionData(ByteWriter writer)
        {
            writer.WriteInt32(autosaveCounter);

            sessionManager.WriteSessionData(writer);
        }

        public void ReadSessionData(ByteReader reader)
        {
            autosaveCounter = reader.ReadInt32();

            sessionManager.ReadSessionData(reader);
        }

        public int GetFactionId(ZoneManager zoneManager)
        {
            return factionData.First(kv => kv.Value.zoneManager == zoneManager).Key;
        }
        public AreaManager AllAreaManager()
        {
            AreaManager areaManager = new AreaManager(this.map);

            foreach (var data in factionData)
            {
                foreach (var area in data.Value.areaManager.AllAreas)
                {
                    areaManager.areas.Add(area);
                }
            }
            return areaManager;
        }
    }



    [HarmonyPatch(typeof(MapDrawer), nameof(MapDrawer.DrawMapMesh))]
    static class ForceShowDialogs
    {
        static void Prefix(MapDrawer __instance)
        {
            if (Multiplayer.Client == null) return;

            var comp = __instance.map.MpComp();

            if (comp.mapDialogs.Any())
            {
                var newDialog = comp.mapDialogs.First().Dialog;
                //If NO mapdialogs (Dialog_NodeTrees) are open, add the first one to the window stack
                if (!Find.WindowStack.IsOpen(typeof(Dialog_NodeTree)) && !Find.WindowStack.IsOpen(newDialog.GetType()))
                {
                    Find.WindowStack.Add(newDialog);
                }
            }
        }
    }

    [HarmonyPatch(typeof(WorldInterface), nameof(WorldInterface.WorldInterfaceUpdate))]
    static class HandleDialogsOnWorldRender
    {
        static void Prefix(WorldInterface __instance)
        {
            if (Multiplayer.Client == null) return;

            if (Find.World.renderer.wantedMode == WorldRenderMode.Planet)
            {
                // Hide trading window for map trades
                if (Multiplayer.WorldComp.trading.All(t => !t.Visible || t.playerNegotiator?.Map != null))
                {
                    if (Find.WindowStack.IsOpen(typeof(TradingWindow)))
                        Find.WindowStack.TryRemove(typeof(TradingWindow), doCloseSound: false);
                }

                // Hide transport loading window
                if (Find.WindowStack.IsOpen(typeof(TransporterLoadingProxy)))
                    Find.WindowStack.TryRemove(typeof(TransporterLoadingProxy), doCloseSound: false);
            }
        }
    }

    [HarmonyPatch(typeof(ListerHaulables))]
    [HarmonyPatch(nameof(ListerHaulables.ListerHaulablesTick))]
    public static class HaulablesTickPatch
    {
        static bool Prefix() => Multiplayer.Client == null || MultiplayerMapComp.tickingFactions;
    }

    [HarmonyPatch(typeof(ResourceCounter))]
    [HarmonyPatch(nameof(ResourceCounter.ResourceCounterTick))]
    public static class ResourcesTickPatch
    {
        static bool Prefix() => Multiplayer.Client == null || MultiplayerMapComp.tickingFactions;
    }
}
