using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.Common;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.Factions;

public static class SharedMapFactionArrival
{
    const int ArrivalRadius = 8;
    const int RequiredCells = 70;
    static readonly HashSet<Type> SupportedParts = new()
    {
        typeof(ScenPart_PlayerFaction), typeof(ScenPart_PlanetLayer), typeof(ScenPart_PlanetLayerFixed),
        typeof(ScenPart_ConfigPage_ConfigureStartingPawns), typeof(ScenPart_ColonyKit), typeof(ScenPart_PlayerPawnsArriveMethod),
        typeof(ScenPart_ForcedHediff), typeof(ScenPart_NoPossessions), typeof(ScenPart_StartingThing_Defined),
        typeof(ScenPart_StartingAnimal), typeof(ScenPart_ScatterThingsNearPlayerStart),
        typeof(ScenPart_ScatterThingsAnywhere), typeof(ScenPart_StartingResearch), typeof(ScenPart_GameStartDialog)
    };

    public static string UnavailableReason(Map map, string creatorName, ulong steamId = 0)
    {
        if (Multiplayer.Client == null || Multiplayer.game == null || !Multiplayer.GameComp.multifaction)
            return "MpVersusEnableMultipleFactions".Translate();
        if (Faction.OfPlayer != Multiplayer.WorldComp.spectatorFaction)
            return "MpVersusSwitchToSpectator".Translate();
        if (map == null || !Find.Maps.Contains(map) || map.IsPocketMap || !map.Tile.LayerDef.SurfaceTiles || map.ParentFaction?.IsPlayer != true)
            return "MpVersusSelectSurfaceColony".Translate();
        if (string.IsNullOrWhiteSpace(creatorName) || creatorName.Length > 40)
            return "MpVersusValidUsernameRequired".Translate();
        var owner = new ColonyOwner(creatorName, steamId);
        if (ColonyOwnership.Instance.HasLivingColony(owner))
            return "MpVersusFactionAlreadySettled".Translate();
        if (!map.mapPawns.AllPawnsSpawned.Any(p => p.Faction?.IsPlayer == true && p.RaceProps.Humanlike) &&
            !ColonyOwnership.Instance.OwnsColonyOn(owner, map))
            return "MpVersusPlayerColonistRequired".Translate();
        return null;
    }

    public static string UnsupportedScenarioReason(Scenario scenario)
    {
        if (scenario?.playerFaction?.factionDef != FactionDefOf.PlayerColony ||
            FactionCreator.GetStartingPawnsCountForScenario(scenario) != 3)
            return "MpVersusThreeColonistScenarioRequired".Translate();

        foreach (var part in scenario.AllParts)
        {
            if (part == null)
                return "MpVersusUnsupportedStartingSupplies".Translate();
            if (!SupportedParts.Contains(part.GetType()))
                return "MpVersusUnsupportedScenarioRule".Translate(part.Label);
        }
        return null;
    }

    public static void LegacyCreateFactionOnMap(Map map, string creatorName, FactionCreationData data, byte[] pawnDraft)
    {
        if (AsyncTimeComp.legacyCommand || ColonyCreation.Current != null)
            CreateFactionOnMap(map, creatorName, data, pawnDraft, Array.Empty<int>());
    }

    public static void CreateFactionOnMap(Map map, string creatorName, FactionCreationData data, byte[] pawnDraft, int[] relations)
    {
        if (!Multiplayer.ExecutingCmds || ColonyCreation.Current == null && !AsyncTimeComp.legacyCommand)
            return;
        var creation = ColonyCreation.Current;
        if (creation != null)
        {
            if (creation.MapId != (map?.uniqueID ?? ScheduledCommand.Global))
                return;
            creatorName = creation.Owner.Name;
        }

        var scenario = creation == null ? data?.scenarioDef?.scenario : Find.Scenario;
        var founder = creation?.Owner ?? new ColonyOwner(creatorName, 0);
        if (data == null || scenario?.playerFaction?.factionDef == null ||
            !PlayerRelations.ValidChoices(relations) ||
            data.generateMap != (map == null) || !data.startingTile.Valid ||
            data.startingTile.layerId >= 0 && !Find.WorldGrid.PlanetLayers.ContainsKey(data.startingTile.layerId) ||
            !Find.WorldGrid.InBounds(data.startingTile) || map != null && data.startingTile != map.Tile ||
            creation != null && (data.scenarioDef != null || data.startingPossessions?.Count > 0))
        {
            Reject("MpVersusFactionSetupFailed".Translate());
            return;
        }

        var validated = ValidatePawns(pawnDraft, scenario);
        if (validated == null) return;
        var name = validated.SelectSingleNode("/root/root/@kit")?.Value;
        var kit = name == null ? null : DefDatabase<ColonyKitDef>.GetNamedSilentFail(name);
        if ((ColonyKits.Supported(scenario) ? kit == null : name != null) || !ValidSettings(data, founder, kit) ||
            kit is { Open: false } && validated.SelectSingleNode("/root/root/xenotypes/li | /root/root/pawns/li/abilities/abilities/*") != null)
        {
            Reject("MpVersusFactionSetupFailed".Translate());
            return;
        }

        if (map == null)
        {
            if (creation == null || ColonyOwnership.Instance.HasLivingColony(creation.Owner) ||
                !TileFinder.IsValidTileForNewSettlement(data.startingTile, new System.Text.StringBuilder()))
            {
                Reject("MpVersusFactionSetupFailed".Translate());
                return;
            }
            FactionCreator.QueueNewMap(creation, data, validated, relations, kit);
            return;
        }

        string reason = UnavailableReason(map, creatorName, creation?.Owner.SteamId ?? 0) ?? UnsupportedScenarioReason(scenario);
        if (reason == null && !KitFits(scenario, kit))
            reason = "MpVersusUnsupportedStartingSupplies".Translate();
        if (reason != null)
        {
            Reject(reason);
            return;
        }

        if (!TryFindArrival(map, out var center, out var cells))
        {
            Reject("MpVersusNoSafeColonySpace".Translate());
            return;
        }

        var previousInit = Current.Game.InitData;
        var previousScenario = Current.Game.Scenario;
        var placeholder = Find.FactionManager.AllFactions.First(f => f.IsPlayer && f != Multiplayer.WorldComp.spectatorFaction);
        var rollback = new SharedMapCreationRollback(map);
        List<AllianceGroups.Change> changes;
        int contextDepth = FactionContext.stack.Count;
        var commandFaction = Faction.OfPlayer;
        void RestoreCommandFaction()
        {
            FactionContext.Set(commandFaction);
            Multiplayer.WorldComp.SetFaction(commandFaction);
            map.MpComp().SetFaction(commandFaction);
        }
        Faction faction;
        try
        {
            SharedMapPawnDraft draft;
            map.PushFaction(placeholder, force: true);
            try { draft = SharedMapPawnDraft.Import(validated); }
            finally { map.PopFaction(); }
            foreach (var pawn in draft.pawns)
                rollback.Track(pawn);
            KitPawns.Validate(kit, draft.pawns);
            // The issuing spectator has no colony ideology. Use the same real
            // colony context as the draft import for the factory's fallback;
            // otherwise a Core-only start tries to convert the imported pawns
            // to the spectator ideology and records an unavailable DLC event.
            map.PushFaction(placeholder, force: true);
            try
            {
                faction = FactionCreator.NewFactionWithIdeo(data.factionName, data.factionColor,
                    scenario.playerFaction.factionDef, data.chooseIdeoInfo ?? new IdeologyData(), kit);
            }
            finally
            {
                map.PopFaction();
                RestoreCommandFaction(); // FactionManager.Add recaches OfPlayer.
            }

            using var creating = new FactionElimination.Creation(faction);
            map.PushFaction(faction, force: true);
            try
            {
                Current.Game.Scenario = scenario;
                Current.Game.InitData = new GameInitData
                {
                    startingPawnCount = 3,
                    startingAndOptionalPawns = draft.pawns,
                    startingPossessions = draft.pawns.ToDictionary(p => p, _ => new List<ThingDefCount>()),
                    startingTile = map.Tile,
                    playerFaction = faction,
                    gameToLoad = FactionCreator.preventSpecialCalculationPathInGenTicksTicksAbs,
                    startedFromEntry = true
                };
                // New faction data starts with an empty allow-list. Restore the
                // vanilla door default, not another player's allow/forbid choices.
                SharedMapDoorDefaults.Initialize(map.listerThings.AllThings,
                    map.MpComp().GetCustomFactionData(faction).unforbidden);
                PreparePawns(draft.pawns, faction);

                foreach (var part in scenario.AllParts)
                {
                    // Scatter belongs to map generation, not another arrival on an existing map.
                    foreach (var thing in part.PlayerStartingThings())
                        rollback.Track(thing);
                    if (part is ScenPart_ScatterThingsNearPlayerStart near)
                    {
                        var thing = ThingMaker.MakeThing(near.thingDef, near.stuff);
                        thing.stackCount = near.count;
                        rollback.Track(thing);
                    }
                }
                foreach (var pawn in draft.pawns)
                {
                    StartingPawnUtility.GeneratePossessions(pawn);
                    foreach (var possession in Current.Game.InitData.startingPossessions[pawn])
                        rollback.Track(StartingPawnUtility.GenerateStartingPossession(possession));
                }

                var stacks = new List<Thing>();
                foreach (var thing in rollback.things.ToList())
                {
                    while (thing.stackCount > thing.def.stackLimit)
                    {
                        var split = thing.SplitOff(thing.def.stackLimit);
                        rollback.Track(split);
                        stacks.Add(split);
                    }
                    stacks.Add(thing);
                }
                if (stacks.Count > cells.Count)
                    throw new InvalidOperationException("The starting kit does not fit in the validated arrival area.");

                for (int i = 0; i < stacks.Count; i++)
                {
                    var thing = stacks[i];
                    if (thing.def.CanHaveFaction)
                        thing.SetFactionDirect(faction);
                    ItemOwnership.Set(thing, faction);
                    GenSpawn.Spawn(thing, cells[i], map);
                    thing.SetForbidden(false, warnOnFail: false);
                }
                FloodFillerFog.FloodUnfog(center, map);
                foreach (var arrival in scenario.AllParts.OfType<ScenPart_PlayerPawnsArriveMethod>())
                    arrival.PostMapGenerate(map); // Starting-pawn thoughts only; never regenerate the map.
                FactionCreator.InitNewGame(scenario);
                Find.World.GetComponent<SharedMapFactionStarts>().starts.Add(new SharedMapFactionStart
                {
                    creatorName = creatorName,
                    factionId = faction.loadID,
                    mapId = map.uniqueID,
                    center = center
                });
            }
            finally
            {
                Current.Game.InitData = previousInit;
                Current.Game.Scenario = previousScenario;
                map.PopFaction();
            }
            changes = EstablishColony(faction, founder, relations);
            draft.RegisterXenotypes();
            ColonyAnimaTrees.Sprout(map);
            map.PushFaction(faction, force: true);
            try { ColonyExostrider.Place(map); }
            finally { map.PopFaction(); }
            creation?.Finish(faction);
        }
        catch (Exception exception)
        {
            try
            {
                Current.Game.InitData = previousInit;
                Current.Game.Scenario = previousScenario;
                while (FactionContext.stack.Count > contextDepth)
                    map.PopFaction();
                RestoreCommandFaction();
                rollback.Rollback();
                Log.Error($"Shared-map faction creation was rolled back: {exception}");
                Reject("MpVersusFactionSetupFailed".Translate());
            }
            catch (Exception cleanupError)
            {
                SharedMapSetupLock.MarkUnsafeState();
                Log.Error($"Shared-map cleanup was incomplete: {new AggregateException(exception, cleanupError)}");
                Reject("MpVersusReloadPreviousSave".Translate());
            }
            return;
        }

        PlayerRelations.Arrived(changes);
        if (TickPatch.currentExecutingCmdIssuedBySelf)
        {
            var session = Multiplayer.session;
            // Do not change local visuals or the real player faction inside the
            // map command's faction/RNG scopes. Let the native packet apply the
            // affiliation after those scopes have unwound.
            OnMainThread.Enqueue(() =>
            {
                if (Multiplayer.session != session || Multiplayer.IsReplay || !Find.Maps.Contains(map))
                    return;
                Rand.PushState();
                try
                {
                    PortraitsCache.Clear();
                    Current.Game.CurrentMap = map;
                    Find.World.renderer.wantedMode = WorldRenderMode.None;
                    CameraJumper.TryJump(center, map);
                    Messages.Message("MpVersusFactionSettled".Translate(faction.Name), MessageTypeDefOf.PositiveEvent, false);
                }
                finally { Rand.PopState(); }
            });
        }
    }

    internal static List<AllianceGroups.Change> EstablishColony(Faction faction, ColonyOwner owner, int[] relations)
    {
        foreach (var loaded in Find.Maps)
        {
            var cache = loaded.attackTargetsCache;
            cache.Notify_FactionAdded(faction);
            var hostile = cache.TargetsHostileToFaction(faction);
            hostile.Clear();
            foreach (var target in cache.allTargets)
                if (target.Thing.HostileTo(faction))
                    hostile.Add(target);
        }

        var retired = ColonyOwnership.Instance.SetFounder(faction, owner);
        return PlayerRelations.Current.Establish(faction, retired, relations);
    }

    static System.Xml.XmlDocument ValidatePawns(byte[] draft, Scenario scenario)
    {
        try { return SharedMapPawnDraft.Validate(draft, scenario, ColonyCreation.Current == null); }
        catch (Exception exception)
        {
            Log.Warning($"Rejected starting colonists: {exception.Message}");
            Reject("MpVersusStartingColonistsPrepareFailed".Translate());
            return null;
        }
    }

    internal static void PreparePawns(List<Pawn> pawns, Faction faction)
    {
        var kit = ColonyKits.Of(faction);
        for (int i = 0; i < pawns.Count; i++)
        {
            var pawn = pawns[i];
            pawn.SetFactionDirect(faction);
            // The import placeholder was never a belief held by this founder.
            if (kit != null && pawn.Ideo != faction.ideos.PrimaryIdeo && !pawn.DevelopmentalStage.Baby())
                pawn.ideo.ideo = null;
            pawn.ideo.SetIdeo(faction.ideos.PrimaryIdeo);
            PawnComponentsUtility.AddAndRemoveDynamicComponents(pawn);
            pawn.outfits.CurrentApparelPolicy = Current.Game.outfitDatabase.DefaultOutfit();
            pawn.drugs.CurrentPolicy = Current.Game.drugPolicyDatabase.DefaultDrugPolicy();
            pawn.foodRestriction.CurrentFoodPolicy = Current.Game.foodRestrictionDatabase.DefaultFoodRestriction();
            pawn.needs.AddOrRemoveNeedsAsAppropriate();
            if (kit is { Open: false })
            {
                KitPawns.Dress(pawn, kit.founders[i]);
                // Generate fresh ability and verb IDs in simulation.
                foreach (var gene in pawn.genes.GenesListForReading)
                    if (gene.def.abilities != null)
                        foreach (var ability in gene.def.abilities)
                            pawn.abilities.GainAbility(ability);
            }
            else
                PawnApparelGenerator.GenerateStartingApparelFor(pawn, new PawnGenerationRequest(
                    pawn.kindDef, faction, PawnGenerationContext.PlayerStarter, Find.GameInitData.startingTile));
            pawn.workSettings.DisableAll();
        }
        // Same initial work policy as GameInitData.PrepForMapGen, without
        // consulting the issuer's UI-only pawn-generation-request cache.
        foreach (var work in DefDatabase<WorkTypeDef>.AllDefs)
        {
            var eligible = pawns.Where(p => !p.WorkTypeIsDisabled(work)).ToList();
            var skilled = eligible.Where(p => work.alwaysStartActive || p.skills.AverageOfRelevantSkillsFor(work) >= 6f).ToList();
            if (skilled.Count == 0 && eligible.Count > 0)
                skilled.Add(eligible.OrderByDescending(p => p.skills.AverageOfRelevantSkillsFor(work)).ThenBy(p => p.thingIDNumber).First());
            foreach (var pawn in skilled)
                pawn.workSettings.SetPriority(work, 3);
        }
    }

    static bool TryFindArrival(Map map, out IntVec3 center, out List<IntVec3> cells)
    {
        center = IntVec3.Invalid;
        cells = null;
        var colonists = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction?.IsPlayer == true).OrderBy(p => p.thingIDNumber).ToList();
        var obstacles = colonists.Select(p => p.Position)
            .Concat(map.listerBuildings.allBuildingsColonist.Select(b => b.Position))
            .Concat(Find.World.GetComponent<SharedMapFactionStarts>().starts.Where(s => s.mapId == map.uniqueID).Select(s => s.center)).ToList();

        IEnumerable<IntVec3> AvailableCells(IntVec3 candidate) => CellRect.CenteredOn(candidate, ArrivalRadius).Cells
            .Where(c => SafeCell(c, map))
            .Where(c => map.reachability.CanReach(candidate, c, PathEndMode.OnCell, TraverseParms.For(TraverseMode.PassDoors, Danger.Deadly)));

        bool ValidCandidate(IntVec3 candidate) => SafeCell(candidate, map) &&
            (colonists.Count == 0 || map.reachability.CanReach(colonists[0].Position, candidate, PathEndMode.OnCell, TraverseParms.For(TraverseMode.PassDoors, Danger.Deadly))) &&
            AvailableCells(candidate).Take(RequiredCells).Count() == RequiredCells;

        if (obstacles.Count == 0)
            obstacles.Add(map.Center);
        if (!SharedMapSpawnPlacement.TryFind(map.Size, obstacles, ValidCandidate, out center))
            return false;

        var arrivalCenter = center;
        cells = AvailableCells(arrivalCenter).OrderBy(c => (c - arrivalCenter).LengthHorizontalSquared)
            .ThenBy(c => c.z).ThenBy(c => c.x).ToList();
        return true;
    }

    static bool ValidSettings(FactionCreationData data, ColonyOwner founder, ColonyKitDef kit)
    {
        if (string.IsNullOrWhiteSpace(data.factionName) || data.factionName.Length > 40 ||
            data.factionName.Any(char.IsControl) || ColonyOwnership.Instance.NameTaken(data.factionName, founder))
            return false;
        for (int i = 0; i < 4; i++)
            if (!(data.factionColor[i] >= 0f && data.factionColor[i] <= 1f))
                return false;
        var info = data.chooseIdeoInfo;
        if (info == null)
            return false;
        if (kit is { Open: false })
            return ModsConfig.IdeologyActive && !Find.IdeoManager.classicMode && info.SelectedIdeo == null;
        if (!ModsConfig.IdeologyActive || Find.IdeoManager.classicMode)
            return info.SelectedIdeo == null;
        return info.SelectedIdeo?.memes != null && info.SelectedStyles is { Count: > 0 and <= 3 } &&
            !info.SelectedStyles.Any(s => s?.fixedIdeoOnly == true) &&
            !info.SelectedStyles.Where(s => s != null).GroupBy(s => s).Any(group => group.Count() > 1) &&
            (info.SelectedStructure == null || info.SelectedStructure.category == MemeCategory.Structure &&
                IdeoUtility.IsMemeAllowedFor(info.SelectedStructure, Find.Scenario.playerFaction.factionDef));
    }

    static bool KitFits(Scenario scenario, ColonyKitDef kit)
    {
        long count = 3;
        foreach (var part in scenario.AllParts)
        {
            if (part is ScenPart_ColonyKit)
            {
                if (kit == null || kit.animals.Any(a => a.kind == null)) return false;
                count += kit.animals.Count;
                foreach (var item in kit.supplies)
                {
                    if (item.thing == null || item.count <= 0 || item.thing.stackLimit <= 0 ||
                        item.thing.MadeFromStuff && item.stuff?.stuffProps?.CanMake(item.thing) != true ||
                        item.thing.category == ThingCategory.Building && !item.thing.Minifiable)
                        return false;
                    count += ((long)item.count + item.thing.stackLimit - 1) / item.thing.stackLimit;
                }
            }
            else if (part is ScenPart_StartingThing_Defined || part is ScenPart_ScatterThingsNearPlayerStart)
            {
                var things = (ScenPart_ThingCount)part;
                if (things.thingDef == null || things.count <= 0 || things.thingDef.stackLimit <= 0 ||
                    things.thingDef.MadeFromStuff && (things.stuff?.stuffProps == null || !things.stuff.stuffProps.CanMake(things.thingDef)) ||
                    things.thingDef.category == ThingCategory.Building && !things.thingDef.Minifiable ||
                    part is ScenPart_ScatterThingsNearPlayerStart && things.thingDef.category != ThingCategory.Item)
                    return false;
                count += ((long)things.count + things.thingDef.stackLimit - 1) / things.thingDef.stackLimit;
            }
            else if (part is ScenPart_StartingAnimal animals)
            {
                if (animals.count < 0)
                    return false;
                count += animals.count;
            }
        }
        return count <= RequiredCells;
    }

    static bool SafeCell(IntVec3 cell, Map map) => cell.InBounds(map) && cell.Standable(map) && !cell.Roofed(map) &&
        cell.GetEdifice(map) == null && cell.GetFirstItem(map) == null && cell.GetFirstPawn(map) == null &&
        !cell.GetThingList(map).Any(t => t is Fire);

    static void Reject(string reason)
    {
        if (TickPatch.currentExecutingCmdIssuedBySelf)
            Messages.Message(reason, MessageTypeDefOf.RejectInput, false);
    }

    public static IEnumerable<Map> FactionMaps(Faction faction)
    {
        foreach (var map in Find.Maps)
            if (IsFactionMap(faction, map))
                yield return map;
    }

    // The caller supplies a loaded map. Test that map directly instead of
    // discovering a faction's maps (and scanning every earlier map's pawns).
    internal static bool IsFactionMap(Faction faction, Map map)
    {
        if (map.ParentFaction == faction)
            return true;

        foreach (var start in Find.World.GetComponent<SharedMapFactionStarts>().starts)
            if (start.factionId == faction.loadID && start.mapId == map.uniqueID)
                return true;

        // AllPawnsSpawned is IReadOnlyList: foreach would box its enumerator.
        var pawns = map.mapPawns.AllPawnsSpawned;
        for (int i = 0; i < pawns.Count; i++)
            if (pawns[i].Faction == faction)
                return true;
        return false;
    }
}

public class SharedMapFactionStarts(World world) : WorldComponent(world)
{
    public List<SharedMapFactionStart> starts = new();

    public override void ExposeData()
    {
        Scribe_Collections.Look(ref starts, "sharedMapFactionStarts", LookMode.Deep);
        starts ??= new List<SharedMapFactionStart>();
    }
}

public class SharedMapFactionStart : IExposable
{
    public string creatorName;
    public int factionId;
    public int mapId;
    public IntVec3 center;

    public void ExposeData()
    {
        Scribe_Values.Look(ref creatorName, "creatorName");
        Scribe_Values.Look(ref factionId, "factionId");
        Scribe_Values.Look(ref mapId, "mapId");
        Scribe_Values.Look(ref center, "center");
    }
}
