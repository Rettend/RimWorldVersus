using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Xml;
using HarmonyLib;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Patches;
using RimWorld;
using RimWorld.Planet;
using Unity.Collections;
using Verse;
using Mp = Multiplayer.Client.Multiplayer;

var managed = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "game-managed-dir.txt")).Trim();
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = Path.Combine(managed, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};
Assembly.GetExecutingAssembly().GetType(nameof(FloorChecks)).GetMethod(nameof(FloorChecks.Run)).Invoke(null, null);

internal static class FloorChecks
{
    private static int checks;
    private static readonly Harmony harmony = new("rwmp.tests.native-floor-wealth");
    private static Faction host, resident, npc;
    private static TerrainDef soil, smooth, floor, bridge, other;
    private static Action terrainEffects;

    public static void Run()
    {
        host = NewFaction(10, true);
        resident = NewFaction(12, true);
        npc = NewFaction(14, false);
        Current.Game = New<Game>();
        Current.Game.World = New<World>();
        Current.Game.World.factionManager = New<FactionManager>();
        Find.FactionManager.allFactions = [host, resident, npc];
        Find.FactionManager.ofPlayer = host;
        Current.ProgramState = ProgramState.Playing;

        soil = Terrain("Soil", 0);
        smooth = Terrain("SmoothGranite", 1);
        floor = Terrain("WoodPlankFloor", 2);
        bridge = Terrain("Bridge", 3);
        bridge.isFoundation = true;
        other = Terrain("ModdedValuableFloor", 4);
        WealthWatcher.cachedTerrainMarketValue = [0, 3, 4, 8, 11];
        NativeFloorValuesReset.Postfix();

        NativeInstructions();
        harmony.Patch(AccessTools.Method(typeof(Log), nameof(Log.Error), [typeof(string)]),
            prefix: new HarmonyMethod(typeof(FloorChecks), nameof(FailNativeLog)));
        foreach (var type in new[] { typeof(PreviewBossWave), typeof(PreviewBabyFood), typeof(PreviewPregnancyApproach), typeof(PreviewInventoryStock), typeof(PreviewCrop), typeof(InspectCrop) })
            harmony.CreateClassProcessor(type).Patch();
        InterfaceReads();
        harmony.CreateClassProcessor(typeof(GrowthChoices)).Patch();
        GrowthOptions();
        Captives();
        MedicalCare();
        Unassignments();
        CommandTargets();
        LooseItems();
        Lifecycle();
        NativeSetters();
        EntryPoints();
        NativeWealthLoop();
        Persistence();
        FallingPod();
        LoadedRelations();
        SavedPawnReferences();
        RebuildAndGravship();
        ZeroValues();
        MixedZeroValues();
        foreach (var method in BossCallerOrder.TargetMethods())
        {
            var instructions = BossCallerOrder.Transpiler(PatchProcessor.GetOriginalInstructions(method)).ToList();
            var copy = instructions.FindIndex(i => i.Calls(AccessTools.Method(typeof(BossCallerOrder), nameof(BossCallerOrder.Candidates))));
            Check(copy > 0 && instructions[copy - 1].Calls(AccessTools.Method(typeof(ListerThings), nameof(ListerThings.ThingsOfDef))),
                method.Name + " copies the live lister before sorting.");
        }
        var callers = new List<Thing> { New<Thing>(), New<Thing>() };
        var firstCaller = callers[0];
        BossCallerOrder.Candidates(callers).Reverse();
        Check(callers[0] == firstCaller, "Cancelling a boss call cannot reorder other callers.");
        var firstQuest = New<Quest>();
        firstQuest.id = 1;
        var secondQuest = New<Quest>();
        secondQuest.id = 10;
        FactionExtensions.owners[firstQuest] = host;
        FactionExtensions.owners[secondQuest] = resident;
        List<string> tags = ["Quest1.askerFaction", "Quest10.bestowingFaction", "Global", "QuestX.bad"];
        var filtered = FactionQuestSignals.ForPlayer(tags, host, [firstQuest, secondQuest]);
        Check(filtered.SequenceEqual(new[] { tags[0], tags[2], tags[3] }) && tags.Count == 4,
            "Hostility affects the actor's quests and leaves other players' tags registered.");
        Check(FactionQuestSignals.ForPlayer(tags, resident, [firstQuest, secondQuest])[0] == tags[1],
            "A different player can later receive the signal for their own quest.");
        var a = new FactionRelation(host, FactionRelationKind.Hostile) { baseGoodwill = -54 };
        var b = new FactionRelation(resident, FactionRelationKind.Ally) { baseGoodwill = 90 };
        NaturalGoodwill.For(a).ticks = 2999999;
        NaturalGoodwill.For(b).ticks = 2999998;
        Check(NaturalGoodwill.Advance(a, 0) == 4 && NaturalGoodwill.Advance(b, 0) == 0,
            "The first colony reaches the natural range while the second keeps its own timer.");
        a.baseGoodwill = -50;
        Check(NaturalGoodwill.Advance(a, 0) == 0 && NaturalGoodwill.Advance(b, 0) == -10,
            "An in-range reset leaves the other colony's cooldown intact.");
        var wasteDef = ThingDefOf.Wastepack;
        ThingDefOf.Wastepack = New<ThingDef>();
        try
        {
            var aPack = New<ThingWithComps>();
            var bPack = New<ThingWithComps>();
            aPack.def = bPack.def = ThingDefOf.Wastepack;
            WasteSource.Record(aPack, host);
            WasteSource.Record(bPack, resident);
            bool stacks = true;
            WasteStack.Postfix(aPack, bPack, ref stacks);
            Check(!stacks, "Waste from different colonies cannot merge.");
            var piece = New<ThingWithComps>();
            piece.def = aPack.def;
            WasteSplit.Postfix(aPack, piece);
            stacks = true;
            WasteStack.Postfix(aPack, piece, ref stacks);
            Check(stacks && WasteSource.Owner(piece) == host, "A split keeps the source colony and can rejoin its stack.");
        }
        finally { ThingDefOf.Wastepack = wasteDef; }

        var queue = new WasteGoodwill(Find.World);
        Find.World.components = [queue];
        foreach (var sender in new[] { host, resident })
        {
            WasteTransport.sender = sender;
            CompDissolutionEffect_Goodwill.pendingGoodwillEvents.Add(new() { amount = 2, tile = new PlanetTile(7) });
            WasteGoodwill.Capture(0, null);
        }
        WasteTransport.sender = null;
        Check(queue.pending.Select(e => e.owner).SequenceEqual(new[] { host.loadID, resident.loadID }) &&
              CompDissolutionEffect_Goodwill.pendingGoodwillEvents.Count == 0,
            "Waste dumped on one tile retains distinct senders until world update.");
        LifeStages();
        Console.WriteLine($"Passed {checks} floor ownership checks (real native value loop/IL/Scribe; game simulation still requires live verification).");
    }

    private static bool SkipStageGraphics() => false;

    private sealed class StageWorker : LifeStageWorker
    {
        public int starts;
        public override void Notify_LifeStageStarted(Pawn pawn, LifeStageDef previousLifeStage) => starts++;
    }

    private static void LifeStages()
    {
        harmony.Patch(AccessTools.Method(typeof(ContentFinder<UnityEngine.Texture2D>), "Get"),
            prefix: new HarmonyMethod(typeof(FloorChecks), nameof(SkipStageGraphics)));
        harmony.Patch(AccessTools.Method(typeof(PawnRenderer), nameof(PawnRenderer.SetAllGraphicsDirty)),
            prefix: new HarmonyMethod(typeof(FloorChecks), nameof(SkipStageGraphics)));
        harmony.CreateClassProcessor(typeof(LoadedLifeStage)).Patch();
        harmony.CreateClassProcessor(typeof(DeadPawnLifeStage)).Patch();
        var pawn = New<Pawn>();
        Spawned(pawn, null);
        pawn.health = New<Pawn_HealthTracker>();
        pawn.def = New<ThingDef>();
        var race = pawn.def.race = New<RaceProperties>();
        var worker = new StageWorker();
        var stage = New<LifeStageDef>();
        stage.workerInt = worker;
        race.lifeStageAges = [new() { def = stage }, new() { def = stage, minAge = 3 }, new() { def = stage, minAge = 13 }];
        var age = pawn.ageTracker = new Pawn_AgeTracker(pawn) { ageBiologicalTicksInt = 13 * 3600000, growth = 0.5f, growthPoints = 0f };

        void Load()
        {
            Scribe.mode = LoadSaveMode.PostLoadInit;
            try { age.ExposeData(); }
            finally { Scribe.mode = LoadSaveMode.Inactive; }
        }

        pawn.health.healthState = PawnHealthState.Dead;
        age.lifeStageChange = true;
        Load();
        var rand = Rand.StateCompressed;
        Check(age.CurLifeStageIndex == 1 && !age.lifeStageChange && worker.starts == 0 && Rand.StateCompressed == rand,
            "Inspecting a loaded dead animal uses growth without queuing a change or calling its worker.");
        age.lifeStageChange = true;
        age.RecalculateLifeStageIndex();
        Check(!age.lifeStageChange, "Recalculating a dead pawn clears the pending health check.");
        Current.Game.tickManager = New<TickManager>();
        age.growth = -1f;
        Load();
        Check(age.Growth == 1f && age.nextGrowthCheckTick == Find.TickManager.TicksGame + 240 &&
            age.CurLifeStageIndex == 2 && !age.lifeStageChange, "Missing growth is initialized during load.");
        pawn.health.healthState = PawnHealthState.Mobile;
        race.intelligence = Intelligence.Humanlike;
        age.growth = 0.5f;
        Load();
        rand = Rand.StateCompressed;
        Check(age.CurLifeStageIndex == 2 && !age.lifeStageChange && worker.starts == 0 && Rand.StateCompressed == rand,
            "Inspecting a living world pawn at a stage boundary uses biological years without a birthday.");
        race.intelligence = Intelligence.Animal;
        pawn.drawer = New<Pawn_DrawTracker>();
        pawn.drawer.renderer = New<PawnRenderer>();
        age.LockCurrentLifeStageIndex(0);
        Check(age.lifeStageChange && worker.starts == 1, "Real changes after resurrection still run the native worker.");
        Load();
        Check(age.CurLifeStageIndex == 0 && age.lifeStageChange && worker.starts == 1, "Load retains stage locks and pending changes.");
        Mp.Client = null;
        pawn.health.healthState = PawnHealthState.Dead;
        Load();
        Check(age.cachedLifeStageIndex == -1 && age.CurLifeStageIndex == 0 && age.lifeStageChange && worker.starts == 2,
            "Single player retains native lazy initialization.");
        Mp.Client = new();
    }

    private sealed class TestOrders : ThingComp
    {
        public Func<bool> WithTarget(Pawn patient) => () => parent.Faction == patient.Faction;
    }

    private static void CommandTargets()
    {
        var pawn = New<Pawn>();
        pawn.factionInt = host;
        pawn.guest = New<Pawn_GuestTracker>();
        pawn.guest.pawn = pawn;
        var jobs = New<Verse.AI.Pawn_JobTracker>();
        jobs.pawn = pawn;
        var patient = New<Pawn>();
        patient.factionInt = resident;
        var selected = new List<object> { patient, pawn, patient };
        CommandTarget.FilterSelection(selected, host);
        Check(selected.Count == 1 && selected[0] == pawn, "A mixed selection keeps only the issuer's pawn.");
        var forced = new List<Pawn> { patient, pawn, patient };
        var drafts = new List<bool> { false, true, false };
        Check(CommandOwnership.AchtungOrder("CancelDrafting", [forced, drafts], host) &&
            forced.Count == 1 && forced[0] == pawn && drafts.SequenceEqual([true]), "Achtung keeps matching draft states for mixed selections.");
        forced = [pawn, patient];
        Check(CommandOwnership.AchtungOrder("ForceWork", [forced], resident) && forced.Count == 1 && forced[0] == patient,
            "Achtung forced work uses only the issuing colony's workers.");
        Check(!CommandOwnership.AchtungOrder("OrderTo", [patient], host) &&
            !CommandOwnership.AchtungOrder("StartThoroughWork", [forced], host), "Achtung rejects stale orders after a transfer.");
        var forbid = New<CompForbiddable>();
        forbid.parent = patient;
        TickPatch.currentExecutingCmdFaction = host;
        Check(CommandOwnership.Method(AccessTools.PropertySetter(typeof(CompForbiddable), nameof(CompForbiddable.Forbidden)), forbid, [true], false),
            "Forbidding a foreign item changes only the issuer's forbidden set.");
        var table = New<Building_WorkTable>();
        table.factionInt = resident;
        var unfinished = New<UnfinishedThing>();
        var bill = New<Bill_ProductionWithUft>();
        bill.billStack = New<BillStack>();
        bill.billStack.billGiver = table;
        unfinished.boundBillInt = bill;
        bill.boundUftInt = unfinished;
        Check(!CommandTarget.Allowed(unfinished, host) && CommandTarget.Allowed(unfinished, resident),
            "An unfinished item follows its work table while bound.");
        bill.boundUftInt = null;
        Check(CommandTarget.Owner(unfinished) == null, "A stale link cannot claim an unfinished item.");
        var orders = new TestOrders { parent = pawn };
        var closure = orders.WithTarget(patient).Target;
        var tracker = New<Pawn_MechanitorTracker>();
        tracker.pawn = pawn;
        var group = New<MechanitorControlGroup>();
        group.tracker = tracker;
        var ability = New<Ability>();
        ability.pawn = pawn;
        var gene = New<Gene>();
        gene.pawn = pawn;
        var condition = New<Hediff>();
        condition.pawn = pawn;
        foreach (var target in new object[] { pawn, jobs, orders, closure, tracker, group, gene, condition, ability })
        {
            Check(CommandTarget.Allowed(target, host), "Own receiver works with a foreign patient.");
            Check(!CommandTarget.Allowed(target, resident), "Another colony cannot operate " + target.GetType().Name);
        }
        var order = AccessTools.Method(typeof(Verse.AI.Pawn_JobTracker), nameof(Verse.AI.Pawn_JobTracker.TryTakeOrderedJob));
        var job = New<Verse.AI.Job>();
        job.targetA = patient;
        TickPatch.currentExecutingCmdFaction = host;
        Check(CommandOwnership.Method(order, jobs, [job], false) &&
              CommandOwnership.Field(group, "mechRechargeThresholds"),
            "The player can order a job involving a foreign pawn and adjust their own recharge range.");
        TickPatch.currentExecutingCmdFaction = resident;
        Check(!CommandOwnership.Method(order, jobs, [job], false) &&
              !CommandOwnership.Field(group, "mechRechargeThresholds"),
            "The target of an order cannot issue it or change the issuer's mechanitor settings.");
        var attack = AccessTools.Method(typeof(SettlementUtility), nameof(SettlementUtility.Attack));
        var caravan = New<Caravan>();
        caravan.factionInt = resident;
        var settlement = New<Settlement>();
        settlement.factionInt = host;
        Check(CommandOwnership.Method(attack, null, [caravan, settlement], false),
            "A caravan may attack a foreign settlement.");
        TickPatch.currentExecutingCmdFaction = host;
        Check(!CommandOwnership.Method(attack, null, [caravan, settlement], false),
            "A settlement cannot order the attacking caravan.");
        var ship = New<TransportShip>();
        var depart = New<ShipJob_FlyAway>();
        depart.transportShip = ship;
        ShipOwnership.Record(ship, host);
        Check(CommandTarget.Allowed(depart, host) && !CommandTarget.Allowed(depart, resident),
            "An unspawned quest shuttle still belongs to the recipient.");
        var cargo = New<ActiveTransporterInfo>();
        ShipOwnership.Record(cargo, resident);
        Check(ShipOwnership.Sender(cargo) == resident, "An unmanned launch remembers the sender.");
        var assembler = New<Building_GeneAssembler>();
        assembler.factionInt = host;
        var link = New<CompAffectedByFacilities>();
        link.parent = assembler;
        var bank = New<Building>();
        bank.factionInt = resident;
        Check(!GeneFacilities.Prefix(link, bank), "A gene bank cannot link across colonies.");
        bank.factionInt = host;
        Check(GeneFacilities.Prefix(link, bank), "A transferred bank can link to its new owner.");
        TickPatch.currentExecutingCmdFaction = null;
        pawn.guest.guestStatusInt = GuestStatus.Prisoner;
        pawn.guest.hostFactionInt = resident;
        Check(!CaptiveGenes.Allowed(pawn, host) && CaptiveGenes.Allowed(pawn, resident),
            "The captor decides whether to absorb genes.");
        Check(!CommandTarget.Allowed(gene, host) && CommandTarget.Allowed(gene, resident), "Captors control prisoner genes.");
        var building = New<Building>();
        foreach (var owner in new[] { null, npc, host, resident })
        {
            building.factionInt = owner;
            Check(CommandTarget.Allowed(building, host) == (owner != resident), "Only foreign player buildings are protected.");
        }
        host.SetRelation(new FactionRelation(resident, FactionRelationKind.Ally));
        Check(BuildingAccess.Shared(building, host), "A living ally can edit the building.");
        Mp.game.worldComp.eliminatedOwners.Add(resident.loadID);
        Check(CommandTarget.Allowed(building, host) && !BuildingAccess.Shared(building, host),
            "Saved elimination unlocks property and ends alliance controls.");
        Mp.game.worldComp.eliminatedOwners.Remove(resident.loadID);
        host.relations.Clear();
        resident.relations.Clear();
    }

    private static void Unassignments()
    {
        var pawn = New<Pawn>();
        pawn.factionInt = host;
        pawn.thingIDNumber = 83;
        pawn.def = New<ThingDef>();
        pawn.def.defName = "Human";
        var parent = New<Building_Bed>();
        parent.factionInt = host;
        foreach (var type in typeof(CompAssignableToPawn).Assembly.GetTypes()
                     .Where(t => !t.IsAbstract && typeof(CompAssignableToPawn).IsAssignableFrom(t)))
        {
            var assignment = (CompAssignableToPawn)RuntimeHelpers.GetUninitializedObject(type);
            assignment.parent = parent;
            assignment.assignedPawns = [pawn];
            var method = AccessTools.Method(type, nameof(CompAssignableToPawn.TryUnassignPawn), [typeof(Pawn), typeof(bool), typeof(bool)]);
            bool Unassign(Faction actor)
            {
                TickPatch.currentExecutingCmdFaction = actor;
                return CommandOwnership.Method(method, assignment, [pawn, true, false], false);
            }
            Check(Unassign(host) && !Unassign(resident), $"Only the owner can release a pawn from {type.Name}.");
            assignment.assignedPawns.Clear();
            Check(!Unassign(host), $"Stale {type.Name} unassignment refused.");
        }
        TickPatch.currentExecutingCmdFaction = null;
    }

    private static bool NoAnomaly() => false;
    private static Building_Bed careBed;

    private static bool CurrentBed(ref Building_Bed __result)
    {
        __result = careBed;
        return false;
    }

    private static void MedicalCare()
    {
        var patient = New<Pawn>();
        patient.mapIndexOrState = -1;
        patient.def = New<ThingDef>();
        patient.def.race = New<RaceProperties>();
        patient.def.race.fleshType = New<FleshTypeDef>();
        patient.def.race.fleshType.isOrganic = true;
        patient.def.race.intelligence = Intelligence.Humanlike;
        patient.health = New<Pawn_HealthTracker>();
        patient.health.healthState = PawnHealthState.Mobile;
        patient.guest = New<Pawn_GuestTracker>();
        patient.guest.pawn = patient;
        bool Allowed(Faction actor)
        {
            TickPatch.currentExecutingCmdFaction = actor;
            return CommandOwnership.Field(patient, "/playerSettings/medCare");
        }

        var bed = AccessTools.Method(typeof(RestUtility), nameof(RestUtility.CurrentBed), [typeof(Pawn), typeof(int?).MakeByRefType()]);
        var entity = AccessTools.PropertyGetter(typeof(RaceProperties), nameof(RaceProperties.IsAnomalyEntity));
        harmony.Patch(entity, prefix: new HarmonyMethod(typeof(FloorChecks), nameof(NoAnomaly)));
        harmony.Patch(bed, prefix: new HarmonyMethod(typeof(FloorChecks), nameof(CurrentBed)));
        try
        {
            var platform = New<Building_HoldingPlatform>();
            platform.factionInt = host;
            patient.holdingOwner = new ThingOwner<Thing>(platform);
            Check(Allowed(host) && !Allowed(resident), "Only the holding platform owner controls entity care.");
            patient.holdingOwner = null;
            Check(!Allowed(host), "A wild pawn outside care has no medical orders.");
            careBed = New<Building_Bed>();
            careBed.factionInt = host;
            Check(Allowed(host) && !Allowed(resident), "The rescuing colony controls wild pawn care.");
            patient.factionInt = npc;
            patient.health.healthState = PawnHealthState.Down;
            Check(Allowed(host) && !Allowed(resident) && !Captivity.CanOperate(patient, host),
                "A downed visitor or enemy in bed can receive care without surgery rights.");
            patient.factionInt = resident;
            Check(!Allowed(host) && Allowed(resident), "A foreign colonist keeps their medical settings.");
            patient.def.race.intelligence = Intelligence.Animal;
            Check(Allowed(host) && !Captivity.CanOperate(patient, host), "A downed foreign animal can receive care.");
            patient.def.race.intelligence = Intelligence.Humanlike;
            patient.factionInt = npc;
            patient.guest.hostFactionInt = resident;
            patient.guest.guestStatusInt = GuestStatus.Prisoner;
            Check(!Allowed(host) && Allowed(resident), "Custody overrides bed ownership.");
            careBed = null;
            patient.guest.guestStatusInt = GuestStatus.Guest;
            patient.health.healthState = PawnHealthState.Mobile;
            Check(!Allowed(host) && Allowed(resident), "The host manages guests and quest lodgers outside bed.");
        }
        finally
        {
            TickPatch.currentExecutingCmdFaction = null;
            careBed = null;
            harmony.Unpatch(entity, HarmonyPatchType.Prefix, harmony.Id);
            harmony.Unpatch(bed, HarmonyPatchType.Prefix, harmony.Id);
        }
    }

    private static void Captives()
    {
        var pawn = New<Pawn>();
        pawn.def = New<ThingDef>();
        pawn.def.race = New<RaceProperties>();
        pawn.def.race.intelligence = Intelligence.Humanlike;
        pawn.health = New<Pawn_HealthTracker>();
        pawn.health.healthState = PawnHealthState.Mobile;
        pawn.factionInt = host;
        pawn.guest = New<Pawn_GuestTracker>();
        pawn.guest.pawn = pawn;
        pawn.guest.guestStatusInt = GuestStatus.Prisoner;
        pawn.guest.hostFactionInt = resident;
        PrisonerEvents(pawn);
        var targets = CaptiveOrders.TargetMethods().Select(m => m.DeclaringType).ToHashSet();
        Check(targets.Contains(typeof(WorkGiver_Warden)) && targets.Contains(typeof(ITab_Pawn_Prisoner)) &&
            !targets.Contains(typeof(FoodUtility)) && !targets.Contains(typeof(SocialProperness)), "Ownership applies to work and tabs, not food.");
        Check(pawn.IsPrisonerOfColony && !CaptiveOrders.Prisoner(pawn), "A captured colonist still eats as a prisoner.");
        Check(!Captivity.CanTreat(pawn, host) && Captivity.CanTreat(pawn, resident), "Only the captor controls medical care.");
        Check(!SendablePawns.Allowed(pawn, host) && SendablePawns.Allowed(pawn, resident), "Only the captor can load a prisoner.");
        var medical = New<BillStack>();
        medical.billGiver = pawn;
        TickPatch.currentExecutingCmdFaction = host;
        Check(!CommandOwnership.Field(medical, "bill") && !Captivity.CanOperate(pawn, host),
            "The original colony cannot change a captive's procedures.");
        TickPatch.currentExecutingCmdFaction = resident;
        Check(CommandOwnership.Field(medical, "bill") && Captivity.CanOperate(pawn, resident),
            "The captor can manage the same procedures it sees.");
        Check(!RecruitOwnCaptives.Prefix(pawn, host) && RecruitOwnCaptives.Prefix(pawn, resident), "Only the captor can recruit a player prisoner.");
        Check(Captivity.Survivor(pawn, host, false) && !Captivity.Survivor(pawn, host, true), "Captives preserve protection but permit restart.");
        pawn.guest.guestStatusInt = GuestStatus.Slave;
        pawn.guest.slaveFactionInt = host;
        pawn.factionInt = resident;
        Check(!SendablePawns.Allowed(pawn, host) && SendablePawns.Allowed(pawn, resident), "Only the captor can load a slave.");
        Check(pawn.IsSlaveOfColony && !CaptiveOrders.Slave(pawn) && Captivity.CanTreat(pawn, resident) &&
              !Captivity.CanTreat(pawn, host), "A slave keeps native status while only the captor can issue orders.");
        Check(Captivity.Survivor(pawn, host, false) && !Captivity.Survivor(pawn, host, true),
            "An enslaved colonist protects the original colony but permits restart.");
        pawn.guest.slaveFactionInt = null;
        pawn.guest.guestStatusInt = GuestStatus.Prisoner;
        pawn.factionInt = npc;
        Check(pawn.IsPrisonerOfColony && !CaptiveOrders.Prisoner(pawn), "A raider held by the other colony is still a prisoner.");
        pawn.guest.hostFactionInt = npc;
        Check(RecruitOwnCaptives.Prefix(pawn, host), "A quest rescue can recruit an NPC captive.");
        pawn.factionInt = host;
        pawn.guest.hostFactionInt = null;
        pawn.guest.guestStatusInt = GuestStatus.Guest;
        Check(Captivity.Survivor(pawn, host, true), "A free colonist prevents a restart.");
        var stage = New<LifeStageDef>();
        pawn.def.race.lifeStageAges = [new LifeStageAge { def = stage }];
        pawn.ageTracker = New<Pawn_AgeTracker>();
        pawn.ageTracker.pawn = pawn;
        pawn.ageTracker.cachedLifeStageIndex = 0;
        foreach (var age in new[] { DevelopmentalStage.Newborn, DevelopmentalStage.Baby, DevelopmentalStage.Child })
        {
            stage.developmentalStage = age;
            Check(Captivity.Survivor(pawn, host, false) && Captivity.Survivor(pawn, host, true) == (age == DevelopmentalStage.Child),
                "Babies preserve property but only a controllable child blocks restart.");
        }
        npc.kidnapped.KidnappedPawnsListForReading.Add(pawn);
        Check(Captivity.Survivor(pawn, host, false) && !Captivity.Survivor(pawn, host, true), "Kidnapping permits restart only.");
        npc.kidnapped.KidnappedPawnsListForReading.Clear();
        pawn.wasLeftBehindStartingPawn = true;
        Check(!Captivity.Survivor(pawn, host, false) && !Captivity.Survivor(pawn, host, true), "Unused candidates never count.");
    }

    private static readonly List<Faction> reactions = new();

    private static bool ObserveReaction()
    {
        reactions.Add(Faction.OfPlayer);
        return false;
    }

    private static bool FailEscape()
    {
        reactions.Add(Faction.OfPlayer);
        throw new InvalidOperationException("escape callback");
    }

    private static void PrisonerEvents(Pawn pawn)
    {
        var comp = Map();
        comp.selectedFaction = host.loadID;
        Spawned(pawn, comp.map);
        var exit = AccessTools.Method(typeof(Pawn), nameof(Pawn.ExitMap));
        var native = PatchProcessor.GetOriginalInstructions(exit, out var generator);
        var player = AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer));
        int comparisons = native.Count(i => i.Calls(player));
        var patched = PrisonerExit.Transpiler(native, generator).ToList();
        Check(patched.Count(i => i.Calls(player)) == comparisons - 1 &&
              patched.Count(i => i.Calls(AccessTools.Method(typeof(PrisonerExit), nameof(PrisonerExit.NotifyEscape)))) == 1,
            "ExitMap changes only the host comparison and escape notification.");
        var captor = PrisonerExit.Captor(pawn);
        Check(PrisonerExit.OwnershipFaction(captor) == resident, "An escaped prisoner's bed is unclaimed for its captor.");
        Mp.game.gameComp.multifaction = false;
        Check(PrisonerExit.OwnershipFaction(PrisonerExit.Captor(pawn)) == host, "Ordinary play keeps native exit ownership.");
        Mp.game.gameComp.multifaction = true;

        harmony.Patch(AccessTools.Method(typeof(GuestUtility), nameof(GuestUtility.Notify_PrisonerEscaped)),
            prefix: new HarmonyMethod(typeof(FloorChecks), nameof(FailEscape)));
        pawn.guest.hostFactionInt = null;
        try { PrisonerExit.NotifyEscape(pawn, captor); }
        catch (InvalidOperationException ex) when (ex.Message == "escape callback") { }
        Check(reactions.SequenceEqual([resident]) && Faction.OfPlayer == host && comp.selectedFaction == host.loadID &&
              FactionExtensions.stack.Count == 0, "Escape uses the original captor and restores context after an exception.");
        pawn.guest.hostFactionInt = resident;

        harmony.CreateClassProcessor(typeof(PrisonerDeath)).Patch();
        var observe = new HarmonyMethod(typeof(FloorChecks), nameof(ObserveReaction));
        foreach (var method in new[] { "AppendThoughts_ForHumanlike", "AppendThoughts_Relations", "FindResponsibleColonist" })
            harmony.Patch(AccessTools.Method(typeof(PawnDiedOrDownedThoughtsUtility), method), prefix: observe);
        harmony.Patch(AccessTools.Method(typeof(HistoryEventsManager), nameof(HistoryEventsManager.RecordEvent)), prefix: observe);
        Current.Game.history = New<History>();
        Current.Game.history.historyEventsManager = New<HistoryEventsManager>();
        pawn.guilt = new Pawn_GuiltTracker(pawn);
        pawn.health.healthState = PawnHealthState.Dead;
        pawn.relations = New<Pawn_RelationsTracker>();
        pawn.relations.everSeenByPlayer = true;
        var third = NewFaction(16, true);
        foreach (var origin in new[] { third, npc })
        {
            reactions.Clear();
            pawn.factionInt = origin;
            PawnDiedOrDownedThoughtsUtility.TryGiveThoughts(pawn, null, PawnDiedOrDownedThoughtsKind.Died);
            var personal = origin == third ? third : resident;
            Check(reactions.SequenceEqual([personal, personal, resident, resident, resident]),
                $"Expected personal and family thoughts then captor events, got {string.Join(",", reactions.Select(f => f.loadID))}.");
            Check(Faction.OfPlayer == host && comp.selectedFaction == host.loadID && FactionExtensions.stack.Count == 0,
                "Death restores the unrelated map owner.");
        }
        pawn.factionInt = host;
        pawn.health.healthState = PawnHealthState.Mobile;
        pawn.relations = null;
        pawn.guilt = null;
        Spawned(pawn, null);

        var xml = new XmlDocument();
        xml.LoadXml("<guest><mpRecoveryMap>1</mpRecoveryMap><mpRecoveryHost>12</mpRecoveryHost></guest>");
        Scribe.mode = LoadSaveMode.LoadingVars;
        Scribe.loader.curXmlParent = xml.DocumentElement;
        AlliedDoors.Expose(pawn);
        Scribe.loader.curXmlParent = null;
        Scribe.mode = LoadSaveMode.Inactive;
        comp.map.reachability = new Reachability(comp.map);
        var cache = comp.map.reachability.cache;
        var a = New<District>();
        var b = New<District>();
        b.ID = 1;
        var rescued = new TraverseParms { pawn = pawn };
        var otherPawn = new TraverseParms { pawn = New<Pawn>() };
        cache.AddCachedResult(a, b, rescued, true);
        cache.AddCachedResult(a, b, otherPawn, true);
        AlliedDoors.CheckExit(pawn);
        Check(cache.Count == 1 && cache.CachedResultFor(a, b, otherPawn) == BoolUnknown.True,
            "Losing recovery access invalidates only the affected pawn's routes.");
        cache.AddCachedResult(a, b, rescued, true);
        AlliedDoors.CheckExit(pawn);
        Check(cache.Count == 2, "Ticks without recovery access leave reachability cached.");

        var map = comp.map;
        map.regionGrid = new RegionGrid(map);
        map.regionAndRoomUpdater = New<RegionAndRoomUpdater>();
        map.regionAndRoomUpdater.Enabled = true;
        map.regionAndRoomUpdater.working = true;
        var region = New<Region>();
        region.type = RegionType.Normal;
        region.valid = true;
        region.districtInt = a;
        a.roomInt = New<Room>();
        a.roomInt.districts = [a];
        map.regionGrid.regionGrid[0] = region;
        pawn.positionInt = Cell(0);
        Spawned(pawn, map);
        pawn.guest.guestStatusInt = GuestStatus.Guest;
        cache.ClearFor(pawn);
        cache.AddCachedResult(a, b, rescued, false);
        Check(cache.CachedResultFor(a, b, rescued) == BoolUnknown.False, "The rescue route starts blocked.");
        AlliedDoors.Recovered(pawn);
        Check(cache.CachedResultFor(a, b, rescued) == BoolUnknown.Unknown && cache.Count == 1,
            "Granting recovery access discards a cached no-path result for just the rescued pawn.");
        pawn.guest.guestStatusInt = GuestStatus.Prisoner;
        AlliedDoors.CheckExit(pawn);
        Spawned(pawn, null);
    }

    private sealed class TestItem : Thing
    {
        public override float MarketValue => 2f;
    }

    private static void LooseItems()
    {
        harmony.CreateClassProcessor(typeof(LooseItemWealth)).Patch();
        var comp = Map();
        var map = comp.map;
        using var fog = map.fogGrid = new FogGrid(map);
        map.components = [];
        map.passingShipManager = new PassingShipManager(map);
        map.listerThings = new ListerThings(ListerThingsUse.Global);
        var haulables = map.listerThings.listsByGroup[(int)ThingRequestGroup.HaulableEver] = [];
        var watcher = new WealthWatcher(map);
        var third = NewFaction(15, true);
        FactionMapData Setup(Faction colony)
        {
            var data = comp.factionData[colony.loadID] = new FactionMapData
            {
                colony = colony,
                factionId = colony.loadID,
                zoneManager = new ZoneManager(map),
                haulDestinationManager = new HaulDestinationManager(map),
                areaManager = New<AreaManager>()
            };
            data.areaManager.map = map;
            var home = New<Area_Home>();
            home.areaManager = data.areaManager;
            home.innerGrid = new BoolGrid(map);
            data.areaManager.areas = [home];
            return data;
        }

        SlotGroup Stockpile(FactionMapData data)
        {
            var zone = New<Zone_Stockpile>();
            zone.zoneManager = data.zoneManager;
            var group = New<SlotGroup>();
            group.parent = zone;
            data.haulDestinationManager.groupGrid[2, 0, 0] = group;
            return group;
        }

        var goods = New<ThingDef>();
        goods.category = ThingCategory.Item;
        Thing Stack(int count, Faction owner)
        {
            var item = New<TestItem>();
            item.def = goods;
            item.thingIDNumber = haulables.Count + 1;
            item.stackCount = count;
            item.positionInt = Cell(2);
            Spawned(item, map);
            haulables.Add(item);
            ItemOwnership.Set(item, owner);
            return item;
        }

        var calculate = AccessTools.Method(typeof(WealthWatcher), "CalculateWealthItems");
        var trade = AccessTools.Method(typeof(ColonyStock), "Prefix").CreateDelegate<Func<Thing, bool>>();
        void CheckStock(FactionMapData data, float wealth, params Thing[] sellable)
        {
            using var scope = new FactionMapScope(map, data.colony);
            map.areaManager = data.areaManager;
            map.zoneManager = data.zoneManager;
            map.haulDestinationManager = data.haulDestinationManager;
            float actual = (float)calculate.Invoke(watcher, null);
            Check(actual == wealth, $"Colony {data.factionId}: expected {wealth} item wealth, got {actual}.");
            Check(haulables.Where(ColonyStock.Available).ToHashSet().SetEquals(sellable) &&
                  haulables.Where(trade).ToHashSet().SetEquals(sellable),
                $"Colony {data.factionId} can sell exactly its own, allied and unowned goods.");
        }

        var hostData = Setup(host);
        var residentData = Setup(resident);
        var thirdData = Setup(third);
        host.SetRelation(new FactionRelation(resident, FactionRelationKind.Neutral));
        var unowned = Stack(7, null);
        CheckStock(hostData, 0, unowned);
        residentData.areaManager.Home.InnerGrid[2] = true;
        CheckStock(residentData, 0, unowned);
        var hostGoods = Stack(3, host);
        CheckStock(hostData, 6, hostGoods, unowned);
        CheckStock(residentData, 0, unowned);

        var group = Stockpile(residentData);
        Check(LooseItemWealth.Storage(Cell(2), comp.Residents) == resident.loadID &&
              LooseItemWealth.Owner(unowned) == null, "A stockpile and home area claim nothing.");
        CheckStock(residentData, 0, unowned);

        var residentGoods = Stack(5, resident);
        CheckStock(hostData, 6, hostGoods, unowned);
        CheckStock(residentData, 10, residentGoods, unowned);
        using (new FactionMapScope(map, host))
            Check(!ColonyStock.Usable(residentGoods), "Neutral goods cannot be taken.");
        hostData.areaManager.Home.InnerGrid[2] = true;
        thirdData.areaManager.Home.InnerGrid[2] = true;
        haulables.Reverse();
        CheckStock(residentData, 10, residentGoods, unowned);
        CheckStock(hostData, 6, hostGoods, unowned);
        CheckStock(thirdData, 0, unowned);

        RelationOffers.Set(host, resident, FactionRelationKind.Hostile);
        using (new FactionMapScope(map, host))
            Check(ColonyStock.Usable(residentGoods), "Enemies may take goods without being able to sell them first.");
        CheckStock(hostData, 6, hostGoods, unowned);
        CheckStock(residentData, 10, residentGoods, unowned);
        ItemOwnership.Set(hostGoods, resident);
        CheckStock(hostData, 0, unowned);
        CheckStock(residentData, 16, hostGoods, residentGoods, unowned);
        ItemOwnership.Set(hostGoods, host);

        RelationOffers.Set(host, resident, FactionRelationKind.Neutral);
        CheckStock(residentData, 10, residentGoods, unowned);
        RelationOffers.Set(host, resident, FactionRelationKind.Ally);
        hostData.allies = [residentData];
        residentData.allies = [hostData];
        CheckStock(hostData, 6, hostGoods, residentGoods, unowned);
        CheckStock(residentData, 10, hostGoods, residentGoods, unowned);
        CheckStock(thirdData, 0, unowned);

        Stockpile(thirdData);
        foreach (var order in new[] { comp.Residents, comp.Residents.Reverse().ToArray() })
            Check(LooseItemWealth.Storage(Cell(2), order) == resident.loadID &&
                  LooseItemWealth.Storage(Cell(2), order, third.loadID) == third.loadID,
                "Overlapping stockpiles prefer the requested colony, then the lowest ID in either order.");
        CheckStock(thirdData, 0, unowned);

        thirdData.haulDestinationManager.groupGrid[2, 0, 0] = null;
        var shelf = New<Building_Storage>();
        shelf.factionInt = third;
        group.parent = shelf;
        Check(LooseItemWealth.Storage(Cell(2), comp.Residents) == third.loadID,
            "Shelves use their actual building faction.");
        Check(LooseItemWealth.Owner(hostGoods) == host && LooseItemWealth.Owner(unowned) == null,
            "A shelf does not change item ownership.");
        CheckStock(hostData, 6, hostGoods, residentGoods, unowned);
        CheckStock(thirdData, 0, unowned);
    }

    private static void NativeInstructions()
    {
        var wealthMethod = AccessTools.Method(typeof(WealthWatcher), "CalculateWealthFloors");
        var original = PatchProcessor.GetOriginalInstructions(wealthMethod);
        var patched = NativeOwnedFloorValues.Transpiler(original).ToList();
        Check(patched.Where(original.Contains).SequenceEqual(original), "Native floor loop, branches, cache reads and fog tests are retained in order.");
        Check(patched.Count(i => i.Calls(AccessTools.Method(typeof(NativeFloorWealth), nameof(NativeFloorWealth.Value)))) == 2,
            "Exactly the two native top/foundation values are filtered.");
        foreach (var method in NativeTerrainStores.TargetMethods())
        {
            var native = PatchProcessor.GetOriginalInstructions(method);
            var owned = NativeTerrainStores.Transpiler(native, method).ToList();
            int count = native.Count(i => i.opcode == OpCodes.Stelem_Ref);
            int expected = method.Name switch
            {
                nameof(TerrainGrid.SetTerrain) => 5,
                nameof(TerrainGrid.SetUnderTerrain) => 1,
                nameof(TerrainGrid.RemoveTopLayer) => 3,
                nameof(TerrainGrid.SetFoundation) => 1,
                nameof(TerrainGrid.RemoveFoundation) => 2,
                nameof(TerrainGrid.SetTempTerrain) => 4,
                nameof(TerrainGrid.RemoveGravshipTerrainUnsafe) => 5,
                _ => throw new Exception("Unexpected target")
            };
            Check(count == expected && owned.Count(i => i.opcode == OpCodes.Stelem_Ref) == 0,
                $"Audited native stores are all intercepted: {method.Name} ({expected}, actual {count}).");
            Check(owned.Where(native.Contains).SequenceEqual(native.Where(i => i.opcode != OpCodes.Stelem_Ref)),
                $"Native validations, forwarding and terrain-change effects are retained: {method.Name}.");
        }

        // Detour only the managed floor calculation, never Unity simulation.
        harmony.CreateClassProcessor(typeof(NativeOwnedFloorValues)).Patch();
    }

    private static void Lifecycle()
    {
        var comp = Map();
        var grid = comp.map.terrainGrid;
        var cell = Cell(1);
        Check(comp.terrainOwnership == null, "Old/untracked maps do not receive a fabricated ledger.");
        NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        Check(comp.terrainOwnership == null, "Generic SetTerrain never claims the ambient host faction.");
        using (NativeFloorWealth.Construct(comp.map, cell, smooth, host))
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, smooth, grid);
        Check(Owner(comp, 1, TerrainLayer.Top) == 10, "An explicit player construction owns its layer before any second faction joins.");
        AcceptanceReport report = true;
        Check(FloorBlueprints.Prefix(other, Cell(1), comp.map, ref report), "The owner can lay a replacement floor.");
        Find.FactionManager.ofPlayer = resident;
        RelationOffers.Set(host, resident, FactionRelationKind.Ally);
        Check(FloorBlueprints.Prefix(other, Cell(1), comp.map, ref report) &&
              !ColonyProperty.BlocksFloor(bridge, Cell(1), comp.map), "An ally may replace a floor or lay a foundation.");
        RelationOffers.Set(host, resident, FactionRelationKind.Hostile);
        Check(ColonyProperty.BlocksFloor(other, Cell(1), comp.map), "War protects the floor again.");
        RelationOffers.Set(host, resident, FactionRelationKind.Neutral);
        Check(!FloorBlueprints.Prefix(other, Cell(1), comp.map, ref report) && !report.Accepted, "Another colony cannot cover a protected floor.");
        Check(ColonyProperty.BlocksFloor(bridge, Cell(1), comp.map), "An instant foundation cannot remove a protected floor.");
        Find.FactionManager.ofPlayer = host;

        comp.factionData[resident.loadID] = new();

        // Native SetTerrain moves a bare smooth floor under the new top floor.
        using (NativeFloorWealth.Construct(comp.map, cell, floor, resident))
        {
            NativeTerrainStores.StoreSetTerrain(grid.underGrid, 1, smooth, grid);
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        }
        Check(Owner(comp, 1, TerrainLayer.Top) == 12 && Owner(comp, 1, TerrainLayer.Under) == 10,
            "Covering another faction's smooth floor keeps separate top/under ownership.");
        using (NativeFloorWealth.Construct(comp.map, cell, bridge, host))
            NativeFloorWealth.Store(grid.foundationGrid, 1, bridge, grid, false);
        Check(Owner(comp, 1, TerrainLayer.Foundation) == 10 && Owner(comp, 1, TerrainLayer.Top) == 12,
            "Bridge/floor ownership is independent at the same cell.");
        NativeFloorWealth.Store(grid.topGrid, 1, smooth, grid, true);
        NativeFloorWealth.Store(grid.underGrid, 1, null, grid, true);
        Check(Owner(comp, 1, TerrainLayer.Top) == 10 && Owner(comp, 1, TerrainLayer.Under) == 0,
            "Removing or destroying a floor restores the underlying owner's layer.");
        NativeFloorWealth.Store(grid.foundationGrid, 1, null, grid, false);
        Check(Owner(comp, 1, TerrainLayer.Foundation) == 0 && Owner(comp, 1, TerrainLayer.Top) == 10,
            "Foundation removal cannot clear a surviving top owner.");
        NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        Check(Owner(comp, 1, TerrainLayer.Top) == 0, "Unknown replacement cannot retain stale ownership.");
        using (NativeFloorWealth.Construct(comp.map, cell, floor, resident))
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        Check(Owner(comp, 1, TerrainLayer.Top) == 12, "Explicit same-def replacement transfers ownership.");
        grid.topGrid[1] = other;
        Check(Owner(comp, 1, TerrainLayer.Top) == 0, "Def identity rejects stale metadata after an unpatched raw grid edit.");

        using (NativeFloorWealth.Construct(comp.map, cell, floor, host))
        {
            using (NativeFloorWealth.Construct(comp.map, Cell(2), floor, resident))
                NativeTerrainStores.StoreSetTerrain(grid.topGrid, 2, floor, grid);
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 3, floor, grid);
        }
        Check(Owner(comp, 1, TerrainLayer.Top) == 10 && Owner(comp, 2, TerrainLayer.Top) == 12 && Owner(comp, 3, TerrainLayer.Top) == 0,
            "Nested scopes restore correctly and cannot claim a different cell.");
        IDisposable exceptional = NativeFloorWealth.Construct(comp.map, Cell(4), floor, resident);
        NativeFrameFloorOwner.Finalizer(exceptional);
        NativeFrameFloorOwner.Finalizer(exceptional);
        NativeTerrainStores.StoreSetTerrain(grid.topGrid, 4, floor, grid);
        Check(Owner(comp, 4, TerrainLayer.Top) == 0, "Exceptional/idempotent scope cleanup cannot leak an owner.");
        Check(NativeFloorWealth.Construct(comp.map, cell, floor, npc) == null, "NPC construction is not attributed to a player.");
        Check(npc.IsPlayer == false && npc.loadID == 14, "NPC faction data is unchanged.");
        NativeTerrainOwnershipReset.Postfix(grid);
        Check(comp.terrainOwnership == null, "Resetting native grids clears obsolete attribution without a cell scan.");
    }

    private static void EntryPoints()
    {
        var comp = Map();
        comp.factionData[resident.loadID] = new();
        var frame = New<Frame>();
        frame.def = New<ThingDef>();
        frame.def.entityDefToBuild = floor;
        frame.factionInt = resident;
        frame.positionInt = Cell(2);
        Spawned(frame, comp.map);
        NativeFrameFloorOwner.Prefix(frame, out var scope);
        Spawned(frame, null); // Native destroys the frame before setting terrain.
        NativeTerrainStores.StoreSetTerrain(comp.map.terrainGrid.topGrid, 2, floor, comp.map.terrainGrid);
        NativeFrameFloorOwner.Finalizer(scope);
        Check(Owner(comp, 2, TerrainLayer.Top) == 12, "Frame attribution uses the captured frame owner, even after destruction and under the host's context.");

        var pawn = New<Pawn>();
        pawn.factionInt = resident;
        Spawned(pawn, comp.map);
        var driver = New<JobDriver_SmoothFloor>();
        driver.pawn = pawn;
        driver.job = New<Verse.AI.Job>();
        driver.job.targetA = Cell(3);
        soil.smoothedTerrain = smooth;
        NativeSmoothFloorOwner.Prefix(driver, out scope);
        NativeTerrainStores.StoreSetTerrain(comp.map.terrainGrid.topGrid, 3, smooth, comp.map.terrainGrid);
        NativeSmoothFloorOwner.Finalizer(scope);
        Check(Owner(comp, 3, TerrainLayer.Top) == 12, "Smoothing belongs to the worker's faction, not the selected host.");

        var designator = New<Designator_Build>();
        designator.entDef = floor;
        Find.FactionManager.ofPlayer = resident;
        Current.Game.currentMapIndex = (sbyte)Current.Game.maps.IndexOf(comp.map);
        Mp.ExecutingCmds = true;
        NativeInstantFloorOwner.Prefix(designator, Cell(4), out scope);
        NativeTerrainStores.StoreSetTerrain(comp.map.terrainGrid.topGrid, 4, floor, comp.map.terrainGrid);
        NativeInstantFloorOwner.Finalizer(scope);
        Check(Owner(comp, 4, TerrainLayer.Top) == 12, "Instant designator construction uses its synchronized faction.");
        Mp.ExecutingCmds = false;
        NativeInstantFloorOwner.Prefix(designator, Cell(5), out scope);
        Check(scope == null, "Unsynchronized interface calls cannot invent instant ownership.");
        Mp.ExecutingCmds = true;
        Find.FactionManager.ofPlayer = host;
    }

    private static void NativeSetters()
    {
        // Run the actual patched native mutation methods. Only their engine/UI
        // notifications are suppressed; grid branches and writes are native IL.
        harmony.Patch(AccessTools.Method(typeof(TerrainGrid), "DoTerrainChangedEffects"),
            prefix: new HarmonyMethod(typeof(FloorChecks), nameof(SkipTerrainEffects)));
        harmony.CreateClassProcessor(typeof(NativeTerrainStores)).Patch();
        harmony.CreateClassProcessor(typeof(NativeGravshipFloorRemoval)).Patch();
        harmony.CreateClassProcessor(typeof(NativeTerrainOwnershipReset)).Patch();
        var comp = Map();
        comp.factionData[12] = new();
        var grid = comp.map.terrainGrid;
        floor.layerable = true;
        using (NativeFloorWealth.Construct(comp.map, Cell(1), smooth, host)) grid.SetTerrain(Cell(1), smooth);
        using (NativeFloorWealth.Construct(comp.map, Cell(1), floor, resident)) grid.SetTerrain(Cell(1), floor);
        Check(Owner(comp, 1, TerrainLayer.Top) == 12 && Owner(comp, 1, TerrainLayer.Under) == 10,
            "Actual patched SetTerrain preserves native layer movement and ownership.");
        grid.RemoveTopLayer(Cell(1), false);
        Check(grid.topGrid[1] == smooth && Owner(comp, 1, TerrainLayer.Top) == 10 && Owner(comp, 1, TerrainLayer.Under) == 0,
            "Actual patched RemoveTopLayer restores the under owner.");
        using (NativeFloorWealth.Construct(comp.map, Cell(2), bridge, host)) grid.SetTerrain(Cell(2), bridge);
        using (NativeFloorWealth.Construct(comp.map, Cell(2), floor, resident)) grid.SetTerrain(Cell(2), floor);
        Check(Owner(comp, 2, TerrainLayer.Foundation) == 10 && Owner(comp, 2, TerrainLayer.Top) == 12,
            "Actual SetTerrain foundation forwarding and floor construction keep separate owners.");
        grid.RemoveTopLayer(Cell(2), false);
        grid.RemoveTopLayer(Cell(2), false); // Exposed foundation routes to RemoveFoundation.
        Check(grid.foundationGrid[2] == null && Owner(comp, 2, TerrainLayer.Foundation) == 0,
            "Actual exposed-foundation removal forwarding clears attribution.");

        using (NativeFloorWealth.Construct(comp.map, Cell(3), smooth, host)) grid.SetTerrain(Cell(3), smooth);
        using (NativeFloorWealth.Construct(comp.map, Cell(3), floor, resident)) grid.SetTerrain(Cell(3), floor);
        var temporary = Terrain("TestTemporaryFloorDestroyer", 5);
        temporary.temporary = true;
        temporary.tempTerrain = new TempTerrainProps { destroysFloors = true };
        Current.ProgramState = ProgramState.MapInitializing;
        grid.SetTempTerrain(Cell(3), temporary);
        Check(grid.topGrid[3] == smooth && Owner(comp, 3, TerrainLayer.Top) == 10 && Owner(comp, 3, TerrainLayer.Under) == 0,
            "Actual temporary-terrain destruction restores underlying attribution.");
        grid.RemoveTempTerrain(Cell(3));
        Current.ProgramState = ProgramState.Playing;
        using (NativeFloorWealth.Construct(comp.map, Cell(4), floor, resident)) grid.SetTerrain(Cell(4), floor);
        grid.SetUnderTerrain(Cell(4), smooth);
        Check(Owner(comp, 4, TerrainLayer.Under) == 0, "Explicit unknown native under replacement does not invent attribution.");
        grid.RemoveTopLayer(Cell(4), false);
        Check(Owner(comp, 4, TerrainLayer.Top) == 0, "An unowned native under layer remains unowned when restored.");

        using (NativeFloorWealth.Construct(comp.map, Cell(5), smooth, host)) grid.SetTerrain(Cell(5), smooth);
        using (NativeFloorWealth.Construct(comp.map, Cell(5), floor, resident)) grid.SetTerrain(Cell(5), floor);
        grid.RemoveGravshipTerrainUnsafe(Cell(5), 5);
        Check(Owner(comp, 5, TerrainLayer.Top) == 10 && Owner(comp, 5, TerrainLayer.Under) == 0,
            "Actual raw gravship removal cannot leave the departing floor's ownership behind.");

        terrainEffects = () =>
        {
            using (NativeFloorWealth.Construct(comp.map, Cell(6), other, resident)) grid.SetTerrain(Cell(6), other);
        };
        using (NativeFloorWealth.Construct(comp.map, Cell(6), floor, host)) grid.SetTerrain(Cell(6), floor);
        Check(Owner(comp, 6, TerrainLayer.Top) == 12 && grid.topGrid[6] == other,
            "An actual reentrant terrain-change callback cannot be overwritten by an outer setter's ownership.");
        terrainEffects = () => throw new InvalidOperationException("test terrain callback");
        try
        {
            using (NativeFloorWealth.Construct(comp.map, Cell(7), floor, host)) grid.SetTerrain(Cell(7), floor);
            throw new Exception("Expected callback failure");
        }
        catch (InvalidOperationException) { }
        Check(Owner(comp, 7, TerrainLayer.Top) == 10, "A notification exception leaves attribution consistent with the already changed native grid.");
        grid.SetTerrain(Cell(7), floor);
        Check(Owner(comp, 7, TerrainLayer.Top) == 0, "Exceptional construction scopes do not leak to the next native setter.");
        grid.ResetGrids();
        Check(comp.terrainOwnership == null, "Actual native grid reset clears the ledger.");
    }

    private static void NativeWealthLoop()
    {
        var comp = Map();
        comp.factionData[12] = new();
        var grid = comp.map.terrainGrid;
        Own(comp, 0, TerrainLayer.Top, floor, host);
        Own(comp, 1, TerrainLayer.Top, floor, resident);
        grid.topGrid[2] = floor; // Legacy/unowned.
        Own(comp, 3, TerrainLayer.Top, floor, host); // Fogged.
        Own(comp, 3, TerrainLayer.Foundation, bridge, resident); // Native counts foundations even in fog.
        Own(comp, 1, TerrainLayer.Foundation, bridge, host);
        Own(comp, 4, TerrainLayer.Under, smooth, resident); // Native does not add underlying terrain separately.
        using var fog = new Fog(comp.map, 1UL << 3);
        var hostWatcher = new WealthWatcher(comp.map);
        var residentWatcher = new WealthWatcher(comp.map);
        comp.watchers[hostWatcher] = host;
        comp.watchers[residentWatcher] = resident;
        Check(Count(hostWatcher) == 12f, "Real native loop counts only host top/foundation values, retaining top fog semantics.");
        Check(Count(residentWatcher) == 12f, "Real native loop counts the resident's floor and fogged bridge, not the hidden under layer.");
        Check(!NativeFloorWealth.wealth.scoped, "Harmony finalizer restores the prior wealth context.");
        Mp.Client = null;
        Check(Count(hostWatcher) == 28f, "Single-player uses the untouched native mapwide terrain values.");
        Mp.Client = new();
        Mp.game.gameComp.multifaction = false;
        Check(Count(hostWatcher) == 28f, "Ordinary same-faction multiplayer retains native floor wealth.");
        Mp.game.gameComp.multifaction = true;
        comp.map.fogGrid.fogGrid = default;
        Check(Count(hostWatcher) == 0f, "The native uninitialized-fog early return is retained.");
    }

    private static void Persistence()
    {
        var testMod = New<ModContentPack>();
        testMod.assemblies = new ModAssemblyHandler(testMod);
        testMod.assemblies.loadedAssemblies.Add(Assembly.GetExecutingAssembly());
        LoadedModManager.runningMods.Add(testMod);
        GenTypes.ClearCache();
        var comp = Map();
        Own(comp, 9, TerrainLayer.Foundation, bridge, resident);
        Own(comp, 1, TerrainLayer.Top, floor, host);
        Own(comp, 1, TerrainLayer.Under, smooth, resident);
        foreach (var terrain in new[] { soil, smooth, floor, bridge, other })
            DefDatabase<TerrainDef>.Add(terrain);
        string xml = Scribe.saver.DebugOutputFor(comp.terrainOwnership);
        Check(xml.Contains("<factionId>12</factionId>") && xml.Contains("<terrain>SmoothGranite</terrain>"),
            "Production Scribe persists faction IDs and terrain defs for every layer.");
        var loaded = ReadLedger(xml);
        Check(loaded.Owner(1, TerrainLayer.Top, floor) == 10 && loaded.Owner(1, TerrainLayer.Under, smooth) == 12 &&
              loaded.Owner(9, TerrainLayer.Foundation, bridge) == 12, "Real Scribe roundtrip preserves top/under/foundation attribution.");
        Check(Scribe.saver.DebugOutputFor(loaded) == xml, "Serialized cell/layer order is deterministic after roundtrip.");
        var missing = ReadLedger("<TerrainOwnership />");
        Check(missing.Count == 0, "Missing legacy ledger data stays empty, without territory guesses.");
        NativeFloorWealth.UpdateValues([0, 0, 0, 0, 0]);
        var disabledLoaded = ReadLedger(xml);
        Check(Scribe.saver.DebugOutputFor(disabledLoaded) == xml, "Zero-value mods preserve already saved metadata losslessly.");
        NativeFloorWealth.UpdateValues([0, 3, 4, 8, 11]);
    }

    private static void SavedPawnReferences()
    {
        var writer = new CustomXmlWriter();
        var source = new XmlDocument();
        source.LoadXml("""
            <game><relationshipRecords><records><values><li><references>
            <li>Thing_Human9240</li><li>Thing_Human41876</li>
            </references></li></values></records></relationshipRecords>
            <directRelations><li><otherPawn>Thing_Human39465</otherPawn></li>
            <li><otherPawn>Thing_Human9240</otherPawn></li></directRelations>
            <maps><li><contents><li><def>Human</def><id>Human9240</id></li></contents></li></maps>
            </game>
            """);
        using var reader = new XmlNodeReader(source);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element) writer.WriteStartElement(reader.Name);
            if (reader.NodeType == XmlNodeType.Text) writer.WriteString(reader.Value);
            if (reader.NodeType == XmlNodeType.EndElement) writer.WriteEndElement();
        }
        writer.FinishPawnRelations();
        Check(writer.doc.SelectSingleNode("//references").InnerText == "Thing_Human9240",
            "Drop orphan relationship references and preserve late-saved pawns.");
        Check(writer.doc.SelectNodes("//directRelations/li").Count == 1 &&
              writer.doc.SelectSingleNode("//otherPawn").InnerText == "Thing_Human9240",
            "Unsaved direct relations leave no empty relation on load.");
    }

    private static void LoadedRelations()
    {
        var spectator = NewFaction(11, true);
        var players = new[] { host, spectator, resident, npc };
        Check(!RelationOffers.PlayerPairs(players, null).Any(), "Wait for the spectator cross-reference.");
        host.SetRelation(new FactionRelation(resident, FactionRelationKind.Ally));
        RelationOffers.Normalize(players, spectator);
        Check(host.BaseGoodwillWith(resident) == 100 && resident.BaseGoodwillWith(host) == 100,
            "Load normalizes both directions without native errors.");
        resident.relations.Clear();
        RelationOffers.Normalize(players, spectator);
        Check(resident.RelationKindWith(host) == FactionRelationKind.Ally && spectator.relations.Count == 0 &&
              npc.relations.Count == 0, "Repair one-sided saves without querying spectator or NPC pairs.");
    }

    private static void FallingPod()
    {
        ThingDef Def(string name, ThingCategory category)
        {
            var def = New<ThingDef>();
            def.defName = name;
            def.category = category;
            def.stackLimit = 75;
            def.comps = [];
            DefDatabase<ThingDef>.Add(def);
            return def;
        }

        Current.Game.tickManager = New<TickManager>();
        var pod = new ActiveTransporter
        {
            def = Def("TestPod", ThingCategory.Ethereal), thingIDNumber = 100, age = 27,
            Contents = new RimWorldVersus.VersusStartingSuppliesPodInfo { startingFaction = resident }
        };
        var pawn = new Pawn { def = Def("TestPawn", ThingCategory.Pawn), thingIDNumber = 101, factionInt = resident };
        var item = new Thing { def = Def("TestMeal", ThingCategory.Item), thingIDNumber = 102, stackCount = 17 };
        ((ThingOwner<Thing>)pod.Contents.innerContainer).innerList.AddRange([pawn, item]);
        var document = new XmlDocument();
        document.LoadXml(Scribe.saver.DebugOutputFor(pod));
        Scribe.mode = LoadSaveMode.LoadingVars;
        Scribe.loader.crossRefs.loadedObjectDirectory.RegisterLoaded(resident);
        var loaded = ScribeExtractor.SaveableFromNode<ActiveTransporter>(document.DocumentElement, []);
        DeepProfiler.enabled = false;
        Scribe.loader.FinalizeLoading();
        Check(loaded.age == 27 && loaded.Contents is RimWorldVersus.VersusStartingSuppliesPodInfo info &&
              info.startingFaction == resident && info.parent == loaded, "Falling pod preserves owner and parent.");
        var cargo = loaded.Contents.innerContainer;
        Check(cargo.Count == 2 && cargo[0] is Pawn { thingIDNumber: 101 } colonist &&
              colonist.Faction == resident && colonist.holdingOwner == cargo, "Falling pod preserves colonist.");
        Check(cargo[1].thingIDNumber == 102 && cargo[1].stackCount == 17 && cargo[1].holdingOwner == cargo,
            "Falling pod preserves the supplies.");
    }

    private static void RebuildAndGravship()
    {
        var comp = Map();
        comp.factionData[12] = new();
        comp.selectedFaction = 10;
        Own(comp, 1, TerrainLayer.Top, floor, resident);
        var grid = comp.map.terrainGrid;
        var destroyed = AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.Notify_TerrainDestroyed));
        NativeDestroyedFloorOwner.Prefix(grid, Cell(1), destroyed, out var before);
        NativeFloorWealth.Store(grid.topGrid, 1, soil, grid, false);
        Check(NativeFloorAutoRebuild.Prefix(floor, Cell(1), comp.map, out var rebuild), "Native autorebuild remains the implementation.");
        Check(Faction.OfPlayerSilentFail == resident && comp.selectedFaction == 12,
            "Autorebuild selects the destroyed floor's original faction and Home manager after removal cleared the ledger.");
        NativeFloorAutoRebuild.Finalizer(rebuild);
        NativeFloorAutoRebuild.Finalizer(rebuild);
        NativeDestroyedFloorOwner.Finalizer(before);
        Check(Faction.OfPlayerSilentFail == host && comp.selectedFaction == 10 && FactionExtensions.stack.Count == 0,
            "Autorebuild restores contexts even with repeated exceptional cleanup.");

        Own(comp, 2, TerrainLayer.Top, floor, resident);
        Own(comp, 2, TerrainLayer.Under, smooth, host);
        Own(comp, 2, TerrainLayer.Foundation, bridge, resident);
        NativeGravshipFloorRemoval.Prefix(grid, 2, out var gravBefore);
        NativeGravshipFloorRemoval.Store(grid.foundationGrid, 2, null, grid);
        NativeGravshipFloorRemoval.Store(grid.underGrid, 2, null, grid);
        NativeGravshipFloorRemoval.Store(grid.topGrid, 2, smooth, grid);
        NativeGravshipFloorRemoval.Finalizer(gravBefore);
        Check(Owner(comp, 2, TerrainLayer.Top) == 10 && Owner(comp, 2, TerrainLayer.Under) == 0 && Owner(comp, 2, TerrainLayer.Foundation) == 0,
            "Gravship source cleanup preserves its restored under terrain and clears departing layers.");
    }

    sealed class InTransit(Gravship ship) : IExposable
    {
        public void ExposeData() => GravshipFloors.Persist.Postfix(ship);
    }

    private static void ZeroValues()
    {
        var comp = Map();
        WealthWatcher.cachedTerrainMarketValue = [0, 0, 0, 0, 0];
        NativeFloorValuesReset.Postfix();
        NativeFloorWealth.ResetSession();
        Check(!NativeFloorWealth.hasTerrainWealth, "The fast gate reads actual zero native cached values, independent of package ID.");
        var grid = comp.map.terrainGrid;
        NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        Check(GC.GetAllocatedBytesForCurrentThread() == start && comp.terrainOwnership == null,
            "Ten thousand map generation writes allocate nothing and leave the ledger absent.");
        comp.factionData[resident.loadID] = new();
        Find.FactionManager.ofPlayer = resident;
        RelationOffers.Set(host, resident, FactionRelationKind.Ally);
        var frame = New<Frame>();
        frame.def = New<ThingDef>();
        frame.def.entityDefToBuild = floor;
        frame.factionInt = host;
        frame.positionInt = Cell(1);
        Spawned(frame, comp.map);
        NativeFrameFloorOwner.Prefix(frame, out var scope);
        using (scope) grid.SetTerrain(Cell(1), floor);
        Check(Owner(comp, 1, TerrainLayer.Top) == host.loadID && comp.terrainOwnership.Count == 1,
            "A zero-value floor belongs to its frame owner when an ally finishes it.");
        var fresh = Map();
        var maps = Mp.game.mapComps;
        var slot = maps.IndexOf(fresh);
        var freshGrid = fresh.map.terrainGrid;
        NativeTerrainStores.StoreSetTerrain(freshGrid.topGrid, 1, soil, freshGrid);
        Check(Mp.game.terrainWriteIndex == slot && fresh.terrainOwnership == null,
            "Generation remembers the new map slot without creating a ledger.");
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 125000; ++i)
            NativeTerrainStores.StoreSetTerrain(freshGrid.topGrid, 1, soil, freshGrid);
        Check(GC.GetAllocatedBytesForCurrentThread() == allocated && fresh.terrainOwnership == null,
            "Terrain writes on a second map stay allocation-free while the first has owners.");
        var replacement = new MultiplayerMapComp(fresh.map);
        maps[slot] = replacement;
        Check(NativeFloorWealth.MapComp(fresh.map, terrainWrite: true) == replacement,
            "Replacing a component at the same slot cannot return the old one.");
        maps.RemoveAt(slot);
        Check(NativeFloorWealth.MapComp(fresh.map, terrainWrite: true) == null,
            "A rolled back map no longer resolves to its old component.");
        maps.Insert(0, fresh);
        Check(NativeFloorWealth.MapComp(fresh.map, terrainWrite: true) == fresh && Mp.game.terrainWriteIndex == 0,
            "A moved component is found in its new slot.");
        maps.RemoveAt(0);
        maps.Add(fresh);
        comp.map.thingGrid = new ThingGrid(comp.map);
        foreach (var kind in new[] { FactionRelationKind.Ally, FactionRelationKind.Hostile, FactionRelationKind.Neutral })
        {
            RelationOffers.Set(host, resident, kind);
            foreach (var tool in new Designator[] { New<Designator_RemoveFloor>(), New<Designator_PaintFloor>(), New<Designator_RemovePaint>(), New<Designator_RemoveFloorPaint>() })
            {
                Check(ColonyProperty.MayDesignateFloor(tool, comp.map, Cell(1)) == (kind == FactionRelationKind.Ally),
                    $"{kind}: zero-value floor access for {tool.GetType().Name}.");
                Check(ColonyProperty.MayDesignateFloor(tool, comp.map, Cell(0)), "Legacy unowned floors remain usable.");
            }
        }
        Find.FactionManager.ofPlayer = host;
        using (NativeFloorWealth.Construct(comp.map, Cell(2), bridge, host)) grid.SetFoundation(Cell(2), bridge);
        using (NativeFloorWealth.Construct(comp.map, Cell(2), floor, resident)) grid.SetTerrain(Cell(2), floor);
        var ship = New<Gravship>();
        GravshipFloors.Takeoff.Postfix(ship, comp.map, Cell(1), [Cell(2)]);
        var transit = Scribe.saver.DebugOutputFor(new InTransit(ship));
        var saved = Scribe.saver.DebugOutputFor(comp.terrainOwnership);
        NativeFloorWealth.ResetSession();
        comp.terrainOwnership = ReadLedger(saved);
        Check(NativeFloorWealth.retainedOwnership && Owner(comp, 2, TerrainLayer.Foundation) == 10 &&
            Owner(comp, 2, TerrainLayer.Top) == 12, "Joining a zero-value map preserves both layers.");
        grid.RemoveGravshipTerrainUnsafe(Cell(2), 2);
        var arriving = New<Gravship>();
        var doc = new XmlDocument();
        doc.LoadXml(transit);
        Scribe.loader.curXmlParent = doc.DocumentElement;
        Scribe.mode = LoadSaveMode.LoadingVars;
        GravshipFloors.Persist.Postfix(arriving);
        Scribe.mode = LoadSaveMode.Inactive;
        Scribe.loader.curXmlParent = null;
        Scribe.loader.initer.Clear();
        arriving.rotation = Rot4.South;
        grid.SetFoundation(Cell(4), bridge);
        grid.SetTerrain(Cell(4), floor);
        GravshipFloors.Landing.Postfix(arriving, comp.map, Cell(5));
        Check(Owner(comp, 2, TerrainLayer.Top) == 0 && Owner(comp, 2, TerrainLayer.Foundation) == 0 &&
            Owner(comp, 4, TerrainLayer.Top) == 12 && Owner(comp, 4, TerrainLayer.Foundation) == 10,
            "Rotated gravship landing restores separate zero-value owners after saving in transit.");
        grid.RemoveTopLayer(Cell(4), false);
        Check(ColonyProperty.FloorOwner(comp.map, Cell(4), false) == 10, "The exposed foundation retains its owner.");
        using (NativeFloorWealth.Construct(comp.map, Cell(3), smooth, host)) grid.SetTerrain(Cell(3), smooth);
        using (NativeFloorWealth.Construct(comp.map, Cell(3), floor, resident)) grid.SetTerrain(Cell(3), floor);
        var temp = Terrain("Temporary", 5);
        temp.temporary = true;
        temp.tempTerrain = new TempTerrainProps { destroysFloors = true };
        Current.ProgramState = ProgramState.MapInitializing;
        grid.SetTempTerrain(Cell(3), temp);
        grid.RemoveTempTerrain(Cell(3));
        Current.ProgramState = ProgramState.Playing;
        Check(Owner(comp, 3, TerrainLayer.Top) == 10 && Owner(comp, 3, TerrainLayer.Under) == 0,
            "Temporary terrain reveals the zero-value smooth floor's owner.");
        EntryPoints();
        RebuildAndGravship();
        // Null native grids prove the all-zero branch does not enter the cell loop.
        comp.map.terrainGrid = null;
        comp.map.fogGrid = null;
        Check(Count(new WealthWatcher(comp.map)) == 0f, "All-zero multiplayer wealth skips the native terrain scan.");
        comp.map.terrainGrid = grid;
        Own(comp, 1, TerrainLayer.Top, floor, host);
        NativeTerrainStores.StoreSetTerrain(grid.topGrid, 1, floor, grid);
        Check(Owner(comp, 1, TerrainLayer.Top) == 0, "Replacing an existing zero-value floor still clears stale same-def attribution.");
        WealthWatcher.cachedTerrainMarketValue = [0, 0, 0, 0, 11];
        NativeFloorValuesReset.Postfix();
        Check(NativeFloorWealth.hasTerrainWealth, "One valuable modded terrain re-enables wealth calculation despite zero vanilla floors.");
        using (NativeFloorWealth.Construct(comp.map, Cell(2), other, host))
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 2, other, grid);
        Check(Owner(comp, 2, TerrainLayer.Top) == 10, "Nonzero modded floors use the same ownership rules.");
        using var fog = new Fog(comp.map, 0);
        var watcher = new WealthWatcher(comp.map);
        comp.watchers[watcher] = host;
        Check(Count(watcher) == 11f, "Real native cached zero values stay zero alongside a nonzero modded floor.");
    }

    private static void MixedZeroValues()
    {
        // The real Worthless Floors loadout leaves generated smooth stone at 5.
        NativeFloorWealth.ResetSession();
        WealthWatcher.cachedTerrainMarketValue = [0, 5, 0, 0, 0];
        NativeFloorValuesReset.Postfix();
        var comp = Map();
        var grid = comp.map.terrainGrid;
        comp.map.terrainGrid = null;
        comp.map.fogGrid = null;
        Check(Count(new WealthWatcher(comp.map)) == 0f,
            "An untracked map skips the native scan even when some loaded terrain has value.");
        comp.map.terrainGrid = grid;
        using (NativeFloorWealth.Construct(comp.map, Cell(1), floor, host)) grid.SetTerrain(Cell(1), floor);
        Check(Owner(comp, 1, TerrainLayer.Top) == 10, "Zero-value floors are owned alongside valuable smooth stone.");
        using (NativeFloorWealth.Construct(comp.map, Cell(2), smooth, host))
            NativeTerrainStores.StoreSetTerrain(grid.topGrid, 2, smooth, grid);
        Check(Owner(comp, 2, TerrainLayer.Top) == 10, "Valuable smooth stone still receives its actual owner's attribution.");
        using var fog = new Fog(comp.map, 0);
        var watcher = new WealthWatcher(comp.map);
        comp.watchers[watcher] = host;
        Check(Count(watcher) == 5f, "The real native loop retains the loadout's five-value smooth stone without restoring zero floor prices.");
        grid.SetTerrain(Cell(2), floor);
        Check(Count(watcher) == 0f && Owner(comp, 2, TerrainLayer.Under) == 10,
            "A worthless covering floor hides valuable smooth stone without losing its underlying owner.");
        grid.RemoveTopLayer(Cell(2), false);
        Check(Count(watcher) == 5f, "Removing the worthless covering restores the valuable underlying floor's wealth.");
    }

    private static TerrainOwnership ReadLedger(string xml)
    {
        var document = new XmlDocument();
        document.LoadXml(xml);
        Scribe.mode = LoadSaveMode.LoadingVars;
        Scribe.loader.curXmlParent = document.DocumentElement;
        Scribe.loader.curParent = null;
        Scribe.loader.curPathRelToParent = null;
        var ledger = new TerrainOwnership();
        ledger.ExposeData();
        // This ledger contains defs and value IDs only, with no cross-reference phase.
        Scribe.mode = LoadSaveMode.Inactive;
        Scribe.loader.curXmlParent = null;
        Scribe.loader.initer.Clear();
        return ledger;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InterfaceReads()
    {
        var manager = new GameComponent_Bossgroup(Current.Game);
        var boss = New<BossgroupDef>();
        var first = New<Pawn>();
        var other = New<Pawn>();
        first.def = other.def = New<ThingDef>();
        first.thingIDNumber = 1;
        other.thingIDNumber = 2;
        first.relations = new Pawn_RelationsTracker(first);
        other.relations = new Pawn_RelationsTracker(other);
        var stock = new Pawn_InventoryStockTracker(first);
        var food = New<ThingDef>();
        var group = new InventoryStockGroupDef { min = 1, defaultThingDef = food };
        var tracker = new Pawn_FoodRestrictionTracker(first);
        ITab_Pawn_Feeding.babyConsumableFoods.Add(food);
        Mp.InInterface = true;
        try
        {
            var zone = New<Zone_Growing>();
            zone.cells = [];
            zone.cellsShuffled = true;
            var oldCrop = ThingDefOf.Plant_Toxipotato;
            try
            {
                ThingDefOf.Plant_Toxipotato = New<ThingDef>();
                Check(InspectCrop.Read(zone) == ThingDefOf.Plant_Toxipotato && zone.PlantDefToGrow == InspectCrop.Read(zone)
                    && zone.plantDefToGrow == null, "Inspecting before the crop gizmo reads a default without saving it.");
                zone.plantDefToGrow = food;
                Check(InspectCrop.Read(zone) == food && zone.PlantDefToGrow == food, "An explicit crop overrides the preview.");
            }
            finally { ThingDefOf.Plant_Toxipotato = oldCrop; }
            Check(manager.NumTimesCalledBossgroup(boss) == 0 && manager.timesCalledBossgroups.Count == 0,
                "Previewing the first wave does not save a zero.");
            manager.timesCalledBossgroups[boss] = 3;
            Check(manager.NumTimesCalledBossgroup(boss) == 3, "The preview respects an existing wave.");
            manager.timesCalledBossgroups.Clear();
            Check(first.relations.GetPregnancyApproachForPartner(other) == PregnancyApproach.Normal &&
                first.relations.pregnancyApproaches.Count == 0 && other.relations.pregnancyApproaches.Count == 0,
                "The social card leaves both partners untouched.");
            other.relations.pregnancyApproaches[first] = PregnancyApproach.AvoidPregnancy;
            Check(first.relations.GetPregnancyApproachForPartner(other) == PregnancyApproach.AvoidPregnancy &&
                first.relations.pregnancyApproaches.Count == 0, "A one-sided approach can be read without copying it.");
            Check(tracker.BabyFoodAllowed(food) && tracker.allowedBabyFoodTypes == null, "Feeding defaults need no saved dictionary.");
            Check(stock.GetDesiredCountForGroup(group) == 1 && stock.GetDesiredThingForGroup(group) == food &&
                stock.stockEntries.Count == 0, "Opening the carry column leaves stock calculations unchanged.");
        }
        finally
        {
            Mp.InInterface = false;
            ITab_Pawn_Feeding.babyConsumableFoods.Remove(food);
        }
        Check(manager.NumTimesCalledBossgroup(boss) == 0 && manager.timesCalledBossgroups.ContainsKey(boss),
            "Native job execution still prepares the first wave before Notify_BossgroupCalled.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void GrowthOptions()
    {
        var pawn = New<Pawn>();
        pawn.thingIDNumber = 141;
        pawn.mapIndexOrState = -1;
        pawn.skills = New<Pawn_SkillTracker>();
        var skills = DefDatabase<SkillDef>.AllDefsListForReading;
        var old = skills.ToArray();
        skills.Clear();
        try
        {
            for (int i = 0; i < 6; i++) skills.Add(New<SkillDef>());
            pawn.skills.skills = skills.Select(s => new SkillRecord(pawn, s) { cachedPermanentlyDisabled = BoolUnknown.False }).ToList();
            ChoiceLetter_GrowthMoment Letter()
            {
                var value = New<ChoiceLetter_GrowthMoment>();
                value.pawn = pawn;
                value.arrivalTick = 73581;
                value.passionChoiceCount = 3;
                return value;
            }
            var guest = Letter();
            var host = Letter();
            Mp.InInterface = true;
            guest.TrySetChoices();
            Check(guest.passionChoices == null, "Opening a letter cannot roll choices locally.");
            Mp.InInterface = false;
            using (Rand.Block(10))
            {
                var before = Rand.StateCompressed;
                guest.TrySetChoices();
                Check(Rand.StateCompressed == before && guest.passionChoices.Count == 3, "Growth rolls leave simulation RNG untouched.");
            }
            using (Rand.Block(20)) host.TrySetChoices();
            Check(host.passionChoices.SequenceEqual(guest.passionChoices), "The same birthday offers identical options on both clients.");
            host.passionGainsCount = guest.passionGainsCount = 2;
            using (Rand.Block(30))
            {
                var before = Rand.StateCompressed;
                var pick = GrowthChoices.DefaultOptions(guest);
                Check(Rand.StateCompressed == before && pick.passions.Count == 2 && pick.trait == null,
                    "Timeout selection preserves simulation randomness even without trait options.");
                using (Rand.Block(40))
                    Check(GrowthChoices.DefaultOptions(host).passions.SequenceEqual(pick.passions),
                        "Timeout selection depends only on the birthday and saved choices.");
            }
        }
        finally
        {
            Mp.InInterface = false;
            skills.Clear();
            skills.AddRange(old);
        }
    }

    private static MultiplayerMapComp Map()
    {
        var map = New<Map>();
        map.info = New<MapInfo>();
        map.info.Size = new IntVec3(16, 1, 1);
        map.cellIndices = new CellIndices(map);
        map.terrainGrid = New<TerrainGrid>();
        map.terrainGrid.map = map;
        map.terrainGrid.topGrid = Enumerable.Repeat(soil, 16).ToArray();
        map.terrainGrid.underGrid = new TerrainDef[16];
        map.terrainGrid.foundationGrid = new TerrainDef[16];
        map.terrainGrid.tempGrid = new TerrainDef[16];
        map.terrainGrid.colorGrid = new ColorDef[16];
        map.events = New<MapEvents>();
        var comp = new MultiplayerMapComp(map);
        comp.factionData[10] = new();
        Mp.game.mapComps.Add(comp);
        Current.Game.maps = Mp.game.mapComps.Select(c => c.map).ToList();
        return comp;
    }

    private static int Owner(MultiplayerMapComp comp, int cell, TerrainLayer layer)
    {
        var grid = comp.map.terrainGrid;
        var terrain = layer == TerrainLayer.Top ? grid.topGrid[cell] : layer == TerrainLayer.Under ? grid.underGrid[cell] : grid.foundationGrid[cell];
        return comp.terrainOwnership?.Owner(cell, layer, terrain) ?? 0;
    }

    private static void Own(MultiplayerMapComp comp, int cell, TerrainLayer layer, TerrainDef terrain, Faction faction)
    {
        comp.terrainOwnership ??= new TerrainOwnership();
        comp.terrainOwnership.Set(cell, layer, terrain, faction.loadID);
        NativeFloorWealth.retainedOwnership = true;
        var grid = comp.map.terrainGrid;
        (layer == TerrainLayer.Top ? grid.topGrid : layer == TerrainLayer.Under ? grid.underGrid : grid.foundationGrid)[cell] = terrain;
    }

    private static void Spawned(Thing thing, Map map) => thing.mapIndexOrState = map == null ? (sbyte)-1 : (sbyte)Current.Game.maps.IndexOf(map);
    private static IntVec3 Cell(int cell) => new(cell, 0, 0);
    private static T New<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static Faction NewFaction(int id, bool player) => new() { loadID = id, def = new FactionDef { isPlayer = player } };
    private static TerrainDef Terrain(string name, ushort index)
    {
        var terrain = New<TerrainDef>();
        terrain.defName = name;
        terrain.index = index;
        terrain.tags = new List<string>();
        return terrain;
    }
    private static float Count(WealthWatcher watcher) => (float)AccessTools.Method(typeof(WealthWatcher), "CalculateWealthFloors").Invoke(watcher, null);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
    }

    private static bool FailNativeLog(string text) => throw new Exception("Native error: " + text);
    private static bool SkipTerrainEffects()
    {
        var effect = terrainEffects;
        terrainEffects = null;
        effect?.Invoke();
        return false;
    }

    private sealed class Fog : IDisposable
    {
        private NativeBitArray bits;

        internal Fog(Map map, ulong fogged)
        {
            bits = new NativeBitArray(16, Allocator.Persistent);
            for (int i = 0; i < bits.Length; i++)
                bits.Set(i, (fogged & (1UL << i)) != 0);
            map.fogGrid = New<FogGrid>();
            map.fogGrid.fogGrid = bits;
        }

        public void Dispose() => bits.Dispose();
    }
}
