using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Numbers
{
    internal static void Early()
    {
        try
        {
            var pack = LoadedModManager.RunningModsListForReading.FirstOrDefault(m =>
                string.Equals(m.PackageIdPlayerFacing, "mehni.numbers", StringComparison.OrdinalIgnoreCase));
            if (pack == null) return;
            var fix = new HarmonyMethod(typeof(Numbers), nameof(FixCall)) { after = ["mehni.rimworld.numbers"] };
            new Harmony("rwmt.multiplayer.numbers.il").Patch(
                AccessTools.DeclaredMethod(typeof(PawnColumnWorker_Label), nameof(PawnColumnWorker_Label.DoCell)), transpiler: fix);

            // CreateModClasses catches constructor failures and omits the entry. Only retry a partial Numbers install.
            var type = pack.assemblies.loadedAssemblies.Single(a => a.GetName().Name == "Numbers").GetType("Numbers.Numbers", true);
            if (LoadedModManager.runningModClasses.ContainsKey(type)) return;
            const string id = "mehni.rimworld.numbers";
            var previous = Harmony.GetPatchInfo(AccessTools.Method(typeof(DefGenerator), "GenerateImpliedDefs_PreResolve"));
            if (previous?.Postfixes.Any(p => p.owner == id && p.PatchMethod.DeclaringType == type) != true) return;
            new Harmony(id).UnpatchAll(id);
            LoadedModManager.runningModClasses[type] = (Mod)Activator.CreateInstance(type, pack);
        }
        catch (Exception e) { Log.Error($"Multiplayer: Numbers label patch failed: {e}"); }
    }

    private static bool corrected;

    // Numbers changes the instance method operand to a static helper. CoreCLR rejects the remaining callvirt.
    private static IEnumerable<CodeInstruction> FixCall(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo { IsStatic: true, Name: "SodThisImOut" } method &&
                method.DeclaringType?.FullName == "Numbers.Numbers")
            {
                instruction.opcode = OpCodes.Call;
                corrected = true;
            }
            yield return instruction;
        }
    }

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "Numbers.";
        const string column = root + "PawnColumnWorker_";
        var plan = new ModPatches(assembly, typeof(Numbers));
        if (!corrected) throw new InvalidOperationException("Numbers pawn label call not found.");
        plan.Add(root + "WorldComponent_Numbers", "ExposeData", "Void()", nameof(SinglePlayer));
        plan.Add(root + "MainTabWindow_Numbers", "PopulateLists", "ValueTuple`3()", nameof(Lists));
        plan.Add(root + "MainTabWindow_Numbers", "GetHumanLikeStatDefs", "List`1()", nameof(Stats));
        plan.Add(root + "MainTabWindow_Numbers", "get_Pawns", "IEnumerable`1()", postfix: nameof(Filter));
        plan.Add(root + "OptionsMaker", "Save", "Void()", nameof(Push), finalizer: nameof(Pop));
        plan.Add(column + "Equipment+<>c__DisplayClass7_0", "<DropThing>b__2", "Void()", nameof(Drop));
        plan.Add(column + "Inventory+<>c__DisplayClass4_0", "<DrawThing>b__1", "Void()", nameof(Drop));
        plan.Add(column + "InventoryDropAll", "ClickedIcon", "Void(Pawn)", nameof(DropAll));
        plan.Add(column + "SelfTend", "SetValue", "Void(Pawn,Boolean,PawnTable)", nameof(Tend));
        plan.sync = AccessTools.Method(typeof(Numbers), nameof(Change));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static void Push(out bool __state)
    {
        if (__state = !SinglePlayer()) Rand.PushState();
    }

    private static void Pop(bool __state)
    {
        if (__state) Rand.PopState();
    }

    private static void Filter(ref IEnumerable<Pawn> __result)
    {
        if (!SinglePlayer()) __result = __result.Where(p =>
            !PlayerRelations.Player(p.HostFaction ?? p.Faction) || (p.HostFaction ?? p.Faction) == Multiplayer.RealPlayerFaction);
    }

    // The table normally generates and destroys a soldier, a thrumbo and a corpse to discover stats.
    private static List<StatDef> Columns() => DefDatabase<StatDef>.AllDefsListForReading
        .Where(d => d.category != null && (d.category.defName.Contains("Pawn") || d.category == StatCategoryDefOf.Basics ||
            d.category == StatCategoryDefOf.BasicsImportant)).OrderBy(d => d.label).ToList();

    private static bool Stats(ref List<StatDef> __result)
    {
        if (SinglePlayer()) return true;
        __result = Columns();
        return false;
    }

    private static bool Lists(ref (List<NeedDef>, List<StatDef>, List<StatDef>) __result)
    {
        if (SinglePlayer()) return true;
        var animals = Columns();
        animals.AddRange(DefDatabase<StatDef>.AllDefsListForReading.Where(d =>
            d.category == StatCategoryDefOf.Animals || d.category == StatCategoryDefOf.AnimalProductivity));
        __result = (DefDatabase<NeedDef>.AllDefsListForReading.Where(n => n.showOnNeedList).ToList(), animals,
            DefDatabase<StatDef>.AllDefsListForReading.Where(d => d.category == StatCategoryDefOf.Basics ||
                d.category == StatCategoryDefOf.BasicsNonPawn).ToList());
        return false;
    }

    private enum Action { Drop, DropAll, EnableTend, DisableTend }

    private static bool Drop(Pawn ___selPawn, Thing ___thing)
    {
        if (SinglePlayer()) return true;
        Change(___selPawn, Action.Drop, ___thing.thingIDNumber);
        return false;
    }

    private static bool DropAll(Pawn __0)
    {
        if (SinglePlayer()) return true;
        Change(__0, Action.DropAll, 0);
        return false;
    }

    private static bool Tend(Pawn __0, bool __1)
    {
        if (SinglePlayer()) return true;
        Change(__0, __1 ? Action.EnableTend : Action.DisableTend, 0);
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Change(Pawn pawn, Action action, int id)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || pawn is not { Spawned: true, Dead: false } ||
            (pawn.HostFaction ?? pawn.Faction) != actor) return;
        if (action == Action.DropAll && pawn.inventory != null &&
            (pawn.IsColonistPlayerControlled || pawn.IsPrisoner || pawn.IsAnimal))
            pawn.inventory.DropAllNearPawn(pawn.Position);
        else if (pawn.IsColonistPlayerControlled && pawn.Faction == actor)
        {
            if (action == Action.Drop && pawn.inventory?.innerContainer is { } inventory)
            {
                var item = inventory.FirstOrDefault(t => t.thingIDNumber == id);
                if (item != null && !item.def.destroyOnDrop)
                    inventory.TryDrop(item, pawn.Position, pawn.Map, ThingPlaceMode.Near, out _);
            }
            else if (action is Action.EnableTend or Action.DisableTend && pawn.workSettings != null && pawn.playerSettings != null)
                pawn.playerSettings.selfTend = action == Action.EnableTend;
        }
    }
}
