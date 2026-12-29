using System;
using System.Collections.Generic;
using HarmonyLib;
using Multiplayer.Client.Comp;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Patches;
using Multiplayer.Client.Saving;
using Multiplayer.Client.Util;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client
{
    public class AsyncTimeComp : IExposable, ITickable
    {
        public static Map tickingMap;
        public static Map executingCmdMap;
        internal static bool legacyCommand;

        public float TickRateMultiplier(TimeSpeed speed)
        {
            if (map.MpComp() is not { } comp) return 0f;

            var enforcePause = comp.sessionManager.IsAnySessionCurrentlyPausing(map) ||
                Multiplayer.WorldComp.sessionManager.IsAnySessionCurrentlyPausing(map);

            if (enforcePause)
                return 0f;

            if (mapTicks < slower.forceNormalSpeedUntil)
                return speed == TimeSpeed.Paused ? 0 : 1;

            switch (speed)
            {
                case TimeSpeed.Paused:
                    return 0f;
                case TimeSpeed.Normal:
                    return 1f;
                case TimeSpeed.Fast:
                    return 3f;
                case TimeSpeed.Superfast:
                    if (nothingHappeningCached)
                        return 12f;
                    return 6f;
                case TimeSpeed.Ultrafast:
                    return 15f;
                default:
                    return -1f;
            }
        }

        public TimeSpeed DesiredTimeSpeed
        {
            get => timeSpeedInt;
            set => timeSpeedInt = value;
        }

        public bool Paused => this.ActualRateMultiplier(DesiredTimeSpeed) == 0f;

        public float TimeToTickThrough { get; set; }

        public Queue<ScheduledCommand> Cmds => cmds;

        public int TickableId => map.uniqueID;

        public int GameStartAbsTick
        {
            get
            {
                if (gameStartAbsTickMap == 0)
                {
                    gameStartAbsTickMap = Find.TickManager?.gameStartAbsTick ?? 0;
                }

                return gameStartAbsTickMap;
            }
        }

        public Map map;
        public int mapTicks;
        private int gameStartAbsTickMap;
        private TimeSpeed timeSpeedInt;
        public bool forcedNormalSpeed;
        public int eventCount;

        public TimeSlower slower = new();

        public TickList tickListNormal = new(TickerType.Normal);
        public TickList tickListRare = new(TickerType.Rare);
        public TickList tickListLong = new(TickerType.Long);

        // Shared random state for ticking and commands
        public ulong randState;

        public Queue<ScheduledCommand> cmds = new();

        private int currentPlayerCount;
        public int CurrentPlayerCount => currentPlayerCount;
        public int VTR => CurrentPlayerCount > 0 ? VTRSync.MinimumVtr : VTRSync.MaximumVtr;

        public AsyncTimeComp(Map map, int gameStartAbsTick = 0)
        {
            this.map = map;
            this.gameStartAbsTickMap = gameStartAbsTick;

            // Use the world's constant rand seed and map tile ID as our initial randState.
            // Only fill the seed part, leave the iterations out.
            randState = (uint)Gen.HashCombineInt(map.uniqueID, Find.World.ConstantRandSeed);
        }

        public void Tick()
        {
            var previous = tickingMap;
            tickingMap = map;
            bool entered = false;
            try
            {
                PreContext();
                entered = true;
                map.MapPreTick();
                mapTicks++;
                Find.TickManager.ticksGameInt = mapTicks;

                //Either This line or PathFinderPatch can be commented out
                //ForeCompeleScheduledJobs here can prevent all Multithread Races,
                //but also force pathfinder to be done before tick runing
                //PathFinderPatch is the other way try to snapshot everything worker threads are using
                map.pathFinder.ForceCompleteScheduledJobs();

                tickListNormal.Tick();
                tickListRare.Tick();
                tickListLong.Tick();

                TickMapSessions();

                Find.Storyteller.StorytellerTick();
                if (!Multiplayer.GameComp.multifaction)
                    Find.StoryWatcher.StoryWatcherTick();

                QuestManagerTickAsyncTime();
                FactionLetterTick.Tick(map);

                map.MapPostTick();
                Find.TickManager.ticksThisFrame = 1;
                map.postTickVisuals.ProcessPostTickVisuals();
                Find.TickManager.ticksThisFrame = 0;

                UpdateManagers();
                CacheNothingHappening();
            }
            finally
            {
                try
                {
                    if (entered)
                    {
                        PostContext();
                        Multiplayer.game.sync.TryAddMapRandomState(map.uniqueID, randState);
                        eventCount++;
                    }
                }
                finally { tickingMap = previous; }
            }
        }

        public void TickMapSessions()
        {
            map.MpComp().sessionManager.TickSessions();
        }

        // These are normally called in Map.MapUpdate() and react to changes in the game state even when the game is paused (not ticking)
        // Update() methods are not deterministic, but in multiplayer all game state changes (which don't happen during ticking) happen in commands
        // Thus these methods can be moved to Tick() and ExecuteCmd() by way of this method
        public void UpdateManagers()
        {
            map.regionGrid.UpdateClean();
            map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();

            map.powerNetManager.UpdatePowerNetsAndConnections_First();
            map.glowGrid.GlowGridUpdate_First();
        }

        private readonly Stack<TimeSnapshot> prevTimes = new();
        internal bool InContext => prevTimes.Count != 0;

        public void PreContext(Faction receivingFaction = null)
        {
            int depth = FactionContext.stack.Count;
            var previous = TimeSnapshot.Current();
            bool randomPushed = false;
            try
            {
                map.PushFaction(
                    receivingFaction ?? (!Multiplayer.GameComp.multifaction || map.ParentFaction is { IsPlayer: true }
                        ? map.ParentFaction
                        : Multiplayer.WorldComp.spectatorFaction),
                    force: true);

                TimeSnapshot.GetAndSetFromMap(map);
                Rand.PushState();
                randomPushed = true;
                Rand.StateCompressed = randState;
                map.skyManager.curSkyGlowInt = map.skyManager.CurrentSkyTarget().glow;
                prevTimes.Push(previous);
            }
            catch
            {
                try
                {
                    if (randomPushed)
                        Rand.PopState();
                }
                finally
                {
                    try { previous.Set(); }
                    finally
                    {
                        while (FactionContext.stack.Count > depth)
                            map.PopFaction();
                    }
                }
                throw;
            }
        }

        public void PostContext()
        {
            var previous = prevTimes.Pop();
            try
            {
                try { randState = Rand.StateCompressed; }
                finally { Rand.PopState(); }
            }
            finally
            {
                try { previous.Set(); }
                finally { map.PopFaction(); }
            }
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref currentPlayerCount, "currentPlayerCount");
            Scribe_Values.Look(ref mapTicks, "mapTicks");
            Scribe_Values.Look(ref timeSpeedInt, "timeSpeed");

            Scribe_Values.Look(ref gameStartAbsTickMap, "gameStartAbsTickMap");

            Scribe_Custom.LookULong(ref randState, "randState", 1);
        }

        public void ResetPlayerCount() => currentPlayerCount = 0;

        public int IncreasePlayerCount() => currentPlayerCount += 1;
        // This should never go below 0, this is just defensive programming. Hopefully not needed anymore, but
        // nevertheless still left.
        public int DecreasePlayerCount() => currentPlayerCount = Math.Max(0, currentPlayerCount - 1);

        public static bool keepTheMap;
        public static List<object> prevSelected;

        public void ExecuteCmd(ScheduledCommand cmd)
        {
            CommandType cmdType = cmd.type;
            LoggingByteReader data = new LoggingByteReader(cmd.data);
            data.Log.Node($"{cmdType} Map {map.uniqueID}");

            MpContext context = data.MpContext();

            keepTheMap = false;
            var prevMap = Current.Game.CurrentMap;
            Current.Game.currentMapIndex = (sbyte)map.Index;

            executingCmdMap = map;
            TickPatch.currentExecutingCmdIssuedBySelf = cmd.IsIssuedBySelf() && !TickPatch.Simulating;
            TickPatch.currentExecutingCmdType = cmdType;

            bool entered = false;
            int depth = FactionContext.stack.Count;
            try
            {
                legacyCommand = cmd.sequence == 0;
                TickPatch.currentExecutingCmdFaction = cmd.GetFaction();
                PreContext();
                entered = true;
                map.PushFaction(TickPatch.currentExecutingCmdFaction, force: true);
                ExecuteInContext(cmd, cmdType, data, context);
            }
            finally
            {
                try
                {
                    if (entered)
                    {
                        try
                        {
                            while (FactionContext.stack.Count > depth + 1)
                                map.PopFaction();
                        }
                        finally { PostContext(); }
                    }
                }
                finally
                {
                    TickPatch.currentExecutingCmdIssuedBySelf = false;
                    TickPatch.currentExecutingCmdType = null;
                    TickPatch.currentExecutingCmdFaction = null;
                    legacyCommand = false;
                    executingCmdMap = null;
                    if (!keepTheMap)
                        TrySetCurrentMap(prevMap);
                    keepTheMap = false;
                }
            }

            Multiplayer.game.sync.TryAddCommandRandomState(randState);
            eventCount++;
            if (cmdType != CommandType.MapTimeSpeed)
                Multiplayer.ReaderLog.AddCurrentNode(data);
        }

        private void ExecuteInContext(ScheduledCommand cmd, CommandType cmdType, LoggingByteReader data, MpContext context)
        {
            context.map = map;

            prevSelected = Find.Selector.selected;
            Find.Selector.selected = new List<object>();

            SelectorDeselectPatch.deselected = new List<object>();

            bool prevDevMode = Prefs.data.devMode;
            bool prevGodMode = DebugSettings.godMode;
            try
            {
                Multiplayer.GameComp.playerData.GetValueOrDefault(cmd.playerId)?.SetContext();
                if (cmdType == CommandType.CreateFaction)
                    ColonyCreation.Execute(cmd, data);

                if (cmdType == CommandType.Sync)
                {
                    var handler = SyncUtil.HandleCmd(data);
                    data.Log.current.text = handler.ToString();
                }

                if (cmdType == CommandType.DebugTools)
                {
                    DebugSync.HandleCmd(data);
                }

                if (cmdType == CommandType.MapTimeSpeed && Multiplayer.GameComp.asyncTime)
                {
                    TimeSpeed speed = (TimeSpeed)data.ReadByte();
                    DesiredTimeSpeed = speed;

                    MpLog.Debug("Set map time speed " + speed);
                }

                if (cmdType == CommandType.Designator)
                {
                    HandleDesignator(data);
                }

                UpdateManagers();
            }
            catch (Exception e)
            {
                MpLog.Error($"Map cmd exception ({cmdType}): {e}");
            }
            finally
            {
                DebugSettings.godMode = prevGodMode;
                Prefs.data.devMode = prevDevMode;

                foreach (var deselected in SelectorDeselectPatch.deselected)
                    prevSelected.Remove(deselected);
                SelectorDeselectPatch.deselected = null;

                Find.Selector.selected = prevSelected;
                prevSelected = null;

                Find.MainButtonsRoot.tabs.Notify_SelectedObjectDespawned();
            }
        }

        private static void TrySetCurrentMap(Map map)
        {
            if (!Find.Maps.Contains(map))
            {
                Current.Game.CurrentMap = Find.Maps.Any() ? Find.Maps[0] : null;
                Find.World.renderer.wantedMode = WorldRenderMode.Planet;
            }
            else
            {
                Current.Game.currentMapIndex = (sbyte)map.Index;
            }
        }

        private void HandleDesignator(ByteReader data)
        {
            Container<Area>? prevArea = null;

            bool SetState(Designator designator)
            {
                if (designator is Designator_AreaAllowed)
                {
                    Area area = SyncSerialization.ReadSync<Area>(data);
                    if (area == null) return false;

                    prevArea = Designator_AreaAllowed.selectedArea;
                    Designator_AreaAllowed.selectedArea = area;
                }

                if (designator is Designator_Install)
                {
                    Thing thing = SyncSerialization.ReadSync<Thing>(data);
                    if (thing == null) return false;

                    DesignatorInstall_SetThingToInstall.thingToInstall = thing;
                }

                if (designator is Designator_Zone)
                {
                    Zone zone = SyncSerialization.ReadSync<Zone>(data);
                    if (zone != null && zone.zoneManager == map.zoneManager)
                        Find.Selector.selected.Add(zone);
                }

                if (designator is Designator_Plan_Add designatorPlanAdd)
                {
                    designatorPlanAdd.colorDef = SyncSerialization.ReadSync<ColorDef>(data);
                    designator = designatorPlanAdd;
                }

                if (designator is Designator_Plan_Copy designatorPlanCopy)
                {
                    designatorPlanCopy.cells.Clear();
                    designatorPlanCopy.cells.AddRange(SyncSerialization.ReadSync<List<IntVec3>>(data));
                    designator = designatorPlanCopy;
                }

                if (designator is Designator_Plan_CopySelectionPaste pasteDesignator)
                {
                    pasteDesignator.indices = SyncSerialization.ReadSync<CellIndices>(data);
                    pasteDesignator.rotation = SyncSerialization.ReadSync<Rot4>(data);

                    pasteDesignator.grid.Clear();
                    pasteDesignator.grid.AddRange(SyncSerialization.ReadSync<List<ColorDef>>(data));

                    pasteDesignator.colors.Clear();
                    pasteDesignator.colors.AddRange(SyncSerialization.ReadSync<HashSet<ColorDef>>(data));

                    designator = pasteDesignator;
                }

                return true;
            }

            void RestoreState()
            {
                if (prevArea.HasValue)
                    Designator_AreaAllowed.selectedArea = prevArea.Value.Inner;

                DesignatorInstall_SetThingToInstall.thingToInstall = null;
            }

            var mode = SyncSerialization.ReadSync<DesignatorMode>(data);
            var designator = SyncSerialization.ReadSync<Designator>(data);

            try
            {
                if (designator == null || !SetState(designator)) return;

                if (mode == DesignatorMode.SingleCell)
                {
                    IntVec3 cell = SyncSerialization.ReadSync<IntVec3>(data);
                    DesignatorPatches.ReadAppearance(data, designator);
                    if (PlayerRelations.Active && designator is Designator_Build or Designator_Install or
                        Designator_Deconstruct or Designator_Uninstall or Designator_RemoveFloor or Designator_RemoveFoundation &&
                        !designator.CanDesignateCell(cell)) return;

                    if (designator is Designator_MoveGravship move)
                    {
                        if (!Patches.LandingOrders.Placeable(move, map, cell)) return;
                        move.marker.GravshipRotation = move.deselectedRotation;
                    }
                    designator.DesignateSingleCell(cell);
                    designator.Finalize(true);
                }
                else if (mode == DesignatorMode.MultiCell)
                {
                    IntVec3[] cells = SyncSerialization.ReadSync<IntVec3[]>(data);
                    DesignatorPatches.ReadAppearance(data, designator);

                    designator.DesignateMultiCell(cells);
                }
                else if (mode == DesignatorMode.Thing)
                {
                    Thing thing = SyncSerialization.ReadSync<Thing>(data);
                    if (thing == null) return;

                    if (PlayerRelations.Active && designator is Designator_Deconstruct or Designator_Uninstall &&
                        !designator.CanDesignateThing(thing)) return;
                    designator.DesignateThing(thing);
                    designator.Finalize(true);
                }

                SyncMethods.TryDirtyCurrentPawnTable(designator);
            }
            finally
            {
                RestoreState();
            }
        }

        private bool nothingHappeningCached;

        private void CacheNothingHappening()
        {
            nothingHappeningCached = NothingHappening();
        }

        private bool NothingHappening()
        {
            if (!Multiplayer.GameComp.multifaction)
                return QuietForCurrentFaction();

            foreach (var id in map.MpComp().factionData.Keys)
            {
                if (id == Multiplayer.WorldComp.spectatorFaction.loadID)
                    continue;
                int depth = FactionContext.stack.Count;
                try
                {
                    map.PushFaction(id);
                    if (!QuietForCurrentFaction())
                        return false;
                }
                finally
                {
                    while (FactionContext.stack.Count > depth)
                        map.PopFaction();
                }
            }
            return true;
        }

        private bool QuietForCurrentFaction()
        {
            var list = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer);

            foreach (var pawn in list)
            {
                if (pawn.HostFaction == null && pawn.RaceProps.Humanlike && pawn.Awake())
                    return false;
            }

            return !map.IsPlayerHome || map.dangerWatcher.DangerRating < StoryDanger.Low;
        }

        public override string ToString()
        {
            return $"{nameof(AsyncTimeComp)}_{map}";
        }

        public void QuestManagerTickAsyncTime()
        {
            if (!Multiplayer.GameComp.asyncTime || Paused) return;

            MultiplayerAsyncQuest.TickMapQuests(this);
        }
    }

    public enum DesignatorMode : byte
    {
        SingleCell,
        MultiCell,
        Thing
    }
}
