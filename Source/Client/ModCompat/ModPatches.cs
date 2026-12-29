using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class ModPatches(Assembly assembly, Type hooks)
{
    private static readonly List<string> failed = new();

    internal static bool Ready()
    {
        if (failed.Count == 0) return MapPreview.StopWorker();
        Messages.Message(Refusal(failed), MessageTypeDefOf.RejectInput, false);
        return false;
    }

    private static string Refusal(IReadOnlyCollection<string> mods) =>
        $"Can't host or join. Versus couldn't apply its multiplayer fixes for {string.Join(", ", mods)}. " +
        $"Update Versus or remove {(mods.Count == 1 ? "that mod" : "those mods")}, then restart RimWorld.";

    internal static void Init()
    {
        Install("cyanobot.TalkingIsntEverything", "Talking Isn't Everything", "TalkingIsntEverything", Talking.Resolve);
        Install("Linnun.KeepConverting", "Keep Converting", "KeepConverting", KeepConverting.Resolve);
        Install("Fuu.UsefulTerror", "Useful Terror", "UsefulTerror", UsefulTerror.Resolve);
        Install("m00nl1ght.MapPreview", "Map Preview", "MapPreviewMod", MapPreview.Resolve);
        Install("TheLordDrake.RoomFood", "Room Food", "Room_Food", RoomFood.Resolve);
        Install("seohyeon.OptimizationMeats", "Optimization: Meats", "AlienMeatTest", MeatPolicy.Resolve);
        Install("sarg.smartspeed", "Smart Speed", "SmartSpeed", SmartSpeed.Resolve);
        Install("mehni.numbers", "Numbers", "Numbers", Numbers.Resolve);
        Install("winggar.meaningfulparties", "Wing's Meaningful Parties", "MeaningfulParties", PartyCauses.Resolve);
        Install("nals.facialanimation", "Facial Animation", "FacialAnimation", FacialAnimation.Resolve);
        Install("ninagoblin.alliesarehelpful", "Allies are Helpful", "AlliesAreHelpful", HelpfulAllies.Resolve);
        Install("lornath.diseaseimmunityprogresstracker", "Disease Immunity Progress Tracker", "DiseaseImmunityProgressTracker", DiseaseHistory.Resolve);
        Install("tk421storm.prioritytreatmentressurected", "Priority Treatment Ressurected", "PriorityTreatmentRessurected", PriorityTreatment.Resolve);
        Install("sensiblebedownership.1trickpwnyta", "Sensible Bed Ownership", "SensibleBedOwnership", SensibleBeds.Resolve);
        Install("gondragon.defensivepositions", "Defensive Positions", "DefensivePositions", DefensivePositions.Resolve);
        Install("mlie.customprisonerinteractions", "Custom Prisoner Interactions", "CustomPrisonerInteractions", PrisonerInteractions.Resolve);
        Install("jdalt.gmmsn", "Growth Moments Make Sense Now", "GMMSN", GrowthInheritance.Resolve);
        Install("7h0m4s.rimworld.rimworldlettergravshipready", "Letter Gravship Ready", "RimworldLetterGravShipReady", GravshipReady.Resolve);
        Install("fluffy.pharmacist", "Pharmacist: Represcribed", "PharmacistReprescribed", Pharmacist.Resolve);
        Install("davai.sortedcategories", "Davai's Sorted Categories", "DavaiSortedCategories", SortedCategories.Resolve);
        Install("kathanon.craftwithcolor", "Craft With Color", "CraftWithColor", CraftColor.Resolve);
        Install("kopp.caravanformationimprovements", "Caravan Formation Improvements", "CaravanFormationImprovements", CaravanFormation.Resolve);
        Install("kopp.caravanitemselectionenhanced", "Caravan Item Selection Enhanced", "CaravanItemSelectionEnhanced", CaravanItems.Resolve);
        Install("zeracronius.dynamictradeinterface", "Dynamic Trade Interface", "DynamicTradeInterface", DynamicTrade.Resolve);
        Install("seekiworksmod.no18", "Forced Rearmament", "Forced Rearmament", ForcedRearmament.Resolve);
        Install("memegoddess.mealsonwheels", "Meals On Wheels", "Meals_On_Wheels", MealsOnWheels.Resolve);
        Install("nmeijer.settlementinventory", "Settlement Inventory", "SettlementInventory", SettlementInventory.Resolve);
        Install("andromeda.niceinventorytab", "Nice Inventory Tab", "NiceInventoryTab", NiceInventory.Resolve);
        Install("hicon.nicebilltabexpansion", "Nice Bill Tab - Expansion", "NiceBillTabExpansion", NiceBillExpansion.Resolve);
        Install("andromeda.nicebilltab", "Nice Bill Tab", "NiceBillTab", NiceBills.Resolve);
        Install("dhultgren.smarterconstruction", "Smarter Construction", "SmarterConstruction", Construction.Resolve);
        Install("mlie.smarterdeconstructionandmining", "Smarter Deconstruction and Mining", "SmartDeconstruct", Deconstruction.Resolve);
        Install("dubwise.dubsmintminimap", "Dubs Mint Minimap", "DubsMintMinimap", MintMinimap.Resolve);
        Install("dubwise.dubsmintmenus", "Dubs Mint Menus", "DubsMintMenus", MintMenus.Resolve);
        Install("cerule.cleaningarearelaunched", "Cleaning Area Relaunched", "CleaningAreaRelaunched", Cleaning.Resolve);
        Install("colossalfossil.animalsarefuncontinued", "Animals are fun!", "AnimalsAreFunContinued", Animals.Resolve);
        Install("duz.almosttherefork", "Almost There!", "AT1.6", AlmostThere.Resolve);
        Install("mehni.pickupandhaul", "Pick Up And Haul", "PickUpAndHaul", Hauling.Resolve);
        Install("avilmask.commonsense", "Common Sense", "CommonSense", CommonSense.Resolve);
        Install("keyz182.keyzallowutilities", "Keyz' Allow Utilities", "KeyzAllowUtilities", Keyz.Resolve);
        Install("linnun.bettersliders", "BetterSliders Continued", "BetterSliders", BetterSliders.Resolve);
        Install("seohyeon.yart", "Yet Another Research Tree", "YART", Yart.Prepare);
        Install("memegoddess.searchanddestroy", "Search and Destroy (Continued)", "SearchAndDestroy", SearchAndDestroy.Resolve);
        Install("KLAVY.OverWallCoolerAndVent", "Over Wall Cooler and Vent", "OverWallCoolerVent", OverWall.Resolve);
        Install("hatti.qualitybuilder", "QualityBuilder", "QualityBuilder", QualityBuilder.Resolve);
        Install("rabiosus.minesight", "Mine Sight", "MineSight", MineSight.Resolve);
        Install("AndrewRaphaelLukasik.AllowDeadAnimals", "Allow Dead Animals", "AllowDeadAnimals", DeadAnimals.Resolve);
        Install("lebek.insidezone", "Inside Zone", "InsideZone", InsideZone.Resolve);
        Install("sicafe.chair.overhaul", "Graphic Chair Overhaul 2", "DoubleGraphicLayer", GraphicChairs.Resolve);
        Install("sicefe.senseofdepth", "Sense Of Depth", "SenseOfDepthForTallBuilding", SenseOfDepth.Resolve);
        Install("bellodhr.SeamlessDoors", "Seamless Doors", "SeamlessDoors", SeamlessDoors.Resolve);
        Install("MRK.architectmenuoptimizer", "Architect Menu Optimizer", "ArchitectMenuOptimizer", ArchitectOptimizer.Resolve);
        Install("Uuugggg.MiningPriority", "Mining Priority", "Mining_Priority", MiningPriority.Resolve);
        Install("archie.turrettargetpatch", "Turrets Shoot Hunting Predators", "TurretPatch", PredatorTurrets.Resolve);
        Install("zal.personaldoors", "Personal Doors", "PersonalDoors", PersonalDoors.Resolve);
    }

    private static void Install(string package, string name, string dll, Func<Assembly, ModPatches> resolve)
    {
        var mod = LoadedModManager.RunningModsListForReading.FirstOrDefault(m =>
            string.Equals(m.PackageIdPlayerFacing, package, StringComparison.OrdinalIgnoreCase));
        if (mod == null) return;

        var harmony = new Harmony("rwmt.multiplayer." + package);
        ModPatches plan = null;
        SyncMethod handler = null;
        try
        {
            var assembly = mod.assemblies.loadedAssemblies.SingleOrDefault(a => a.GetName().Name == dll)
                ?? throw new MissingMemberException(dll + ".dll");
            plan = resolve(assembly);
            foreach (var target in plan.targets.Where(t => t.Transpiles))
                Rewrite(target, PatchProcessor.GetOriginalInstructions(target.method));

            if (plan.sync != null)
            {
                if (Sync.methodBaseToInternalId.ContainsKey(plan.sync))
                    throw new InvalidOperationException($"{plan.sync.Name} is already synchronized");
                handler = new SyncMethod(plan.sync.IsStatic ? null : plan.sync.DeclaringType, null, plan.sync, null);
                handler.Validate();
            }

            foreach (var target in plan.targets)
            {
                if (target.Transpiles) replacements.Add(target.method, target);
                harmony.Patch(target.method, Patch(target.prefix), Patch(target.postfix),
                    target.Transpiles ? new HarmonyMethod(typeof(ModPatches), nameof(Transpile)) : null,
                    Patch(target.finalizer));
            }
            plan.RefreshCallers(harmony);
            if (handler != null)
            {
                // Use this mod's Harmony owner so the sync transpiler rolls back with the other patches.
                Sync.methodBaseToInternalId.Add(plan.sync, Sync.internalIdToSyncMethod.Count);
                Sync.internalIdToSyncMethod.Add(handler);
                Sync.handlers.Add(handler);
                harmony.Patch(plan.sync, transpiler: SyncTemplates.CreateTranspiler());
            }
        }
        catch (Exception e)
        {
            failed.Add(name);
            harmony.UnpatchAll(harmony.Id);
            if (handler != null && Sync.handlers.Remove(handler))
            {
                Sync.internalIdToSyncMethod.Remove(handler);
                Sync.methodBaseToInternalId.Remove(plan.sync);
            }
            if (plan != null)
                foreach (var target in plan.targets) replacements.Remove(target.method);
            Multiplayer.loadingErrors = true;
            Log.Error($"Multiplayer: {name} compatibility disabled. {e.GetBaseException().Message}");
        }

        static HarmonyMethod Patch(MethodInfo method) => method == null ? null : new HarmonyMethod(method);
    }

    // Rebuild callers that could have inlined a mod prefix/postfix before our late registration.
    private void RefreshCallers(Harmony harmony)
    {
        var methods = targets.Select(t => t.method).ToHashSet();
        foreach (var original in Harmony.GetAllPatchedMethods().ToArray())
        {
            var info = Harmony.GetPatchInfo(original);
            if (info != null && info.Prefixes.Concat(info.Postfixes).Any(p => methods.Contains(p.PatchMethod)))
                harmony.Patch(original, transpiler: new HarmonyMethod(typeof(ModPatches), nameof(Refresh)));
        }
    }

    private static IEnumerable<CodeInstruction> Refresh(IEnumerable<CodeInstruction> instructions) => instructions;

    internal static void Replace(List<CodeInstruction> il, OpCode opcode, string member, int expected,
        MethodInfo replacement, bool addPawn = false)
    {
        int count = 0;
        for (int i = 0; i < il.Count; i++)
        {
            var instruction = il[i];
            if (instruction.opcode != opcode) continue;
            var name = instruction.operand is MemberInfo m ? m.DeclaringType.FullName + "." + m.Name : instruction.operand as string;
            if (member != name) continue;
            if (addPawn)
            {
                il.Insert(i++, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction));
            }
            instruction.opcode = OpCodes.Call;
            instruction.operand = replacement;
            count++;
        }
        if (count != expected) throw new InvalidOperationException($"Expected {expected} {member ?? opcode.Name}, found {count}.");
    }

    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    internal record Read(FieldInfo field, int count, MethodInfo filter);
    internal record Target(MethodInfo method, MethodInfo prefix, MethodInfo postfix, MethodInfo finalizer, Read[] reads,
        Action<List<CodeInstruction>> change)
    {
        internal bool Transpiles => reads.Length > 0 || change != null;
    }
    internal MethodInfo sync;
    internal readonly List<Target> targets = new();
    private static readonly Dictionary<MethodBase, Target> replacements = new();

    private MethodInfo Hook(string name) => name == null ? null :
        hooks.GetMethod(name, Declared) ?? throw new MissingMethodException(hooks.FullName, name);

    internal Read Filter(string type, string name, int count, string hook)
    {
        var field = assembly.GetType(type, true).GetField(name, Declared);
        var filter = Hook(hook);
        if (field == null || field.FieldType.ToString() != filter.ReturnType.ToString())
            throw new MissingFieldException(type, name);
        return new Read(field, count, filter);
    }

    private void AddTarget(Target target)
    {
        var method = target.method;
        foreach (var hook in new[] { target.prefix, target.postfix, target.finalizer })
        {
            if (hook == null) continue;
            foreach (var arg in hook.GetParameters())
            {
                if (arg.Name == "__state") continue;
                Type source = arg.Name switch
                {
                    "__instance" => method.IsStatic ? null : method.DeclaringType,
                    "__result" => method.ReturnType,
                    var name when name.StartsWith("___") => method.DeclaringType.GetField(name[3..], Declared)?.FieldType,
                    var name when name.StartsWith("__") && int.TryParse(name[2..], out int i) =>
                        method.GetParameters().ElementAtOrDefault(i)?.ParameterType,
                    _ => null
                };
                var expected = arg.ParameterType.IsByRef ? arg.ParameterType.GetElementType() : arg.ParameterType;
                if (source?.IsByRef == true) source = source.GetElementType();
                while (source != null && expected != typeof(object) && source.ToString() != expected.ToString())
                    source = source.BaseType;
                if (source == null)
                    throw new InvalidOperationException($"{method.DeclaringType}.{method.Name} does not match {hook.Name} parameter {arg.Name}");
            }
        }
        targets.Add(target);
    }

    internal void Native(Type type, string name, string prefix = null, string postfix = null, string finalizer = null,
        Type[] parameters = null)
    {
        var method = type.GetMethods(Declared).Single(m => m.Name == name &&
            (parameters == null || m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters)));
        AddTarget(new Target(method, Hook(prefix), Hook(postfix), Hook(finalizer), [], null));
    }

    internal void Add(string type, string name, string signature, string prefix = null, string postfix = null,
        string finalizer = null, Action<List<CodeInstruction>> change = null, params Read[] reads)
    {
        var method = Method(type, name, signature);
        AddTarget(new Target(method, Hook(prefix), Hook(postfix), Hook(finalizer), reads, change));
    }

    internal MethodInfo Method(string type, string name, string signature)
    {
        return assembly.GetType(type, true).GetMethods(Declared).SingleOrDefault(m =>
            m.Name == name && Signature(m) == signature) ?? throw new MissingMethodException(type, name + " " + signature);

        static string Signature(MethodInfo m) =>
            (m.IsStatic ? "static " : "") + m.ReturnType.Name + "(" +
            string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) + ")";
    }

    private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) =>
        Rewrite(replacements[__originalMethod], instructions);

    internal static List<CodeInstruction> Rewrite(Target target, IEnumerable<CodeInstruction> instructions)
    {
        var result = new List<CodeInstruction>();
        var counts = new int[target.reads.Length];
        foreach (var instruction in instructions)
        {
            result.Add(instruction);
            for (int i = 0; i < counts.Length; i++)
            {
                var read = target.reads[i];
                if (instruction.opcode != (read.field.IsStatic ? OpCodes.Ldsfld : OpCodes.Ldfld) ||
                    !read.field.Equals(instruction.operand)) continue;
                result.Add(new CodeInstruction(OpCodes.Call, read.filter));
                counts[i]++;
            }
        }
        for (int i = 0; i < counts.Length; i++)
            if (counts[i] != target.reads[i].count)
                throw new InvalidOperationException($"{target.method.Name}: expected {target.reads[i].count} reads of " +
                    $"{target.reads[i].field.Name}, found {counts[i]}.");
        target.change?.Invoke(result);
        return result;
    }
}
