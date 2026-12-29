using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;

internal static class ModMetadata
{
    private sealed class ModResolver(IEnumerable<string> paths) : MetadataAssemblyResolver
    {
        private readonly PathAssemblyResolver resolver = new(paths);

        public override Assembly Resolve(MetadataLoadContext context, AssemblyName name) =>
            resolver.Resolve(context, name.Name == "UnityEngine.CoreModule" ? new AssemblyName("UnityStubs") : name);
    }

    internal static void Check(Assembly mp, string references, string mods)
    {
        var paths = Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll")
            .Concat(new[] { "Assembly-CSharp.dll", "UnityStubs.dll" }.Select(file => Path.GetFullPath(Path.Combine(references, file))))
            .Append(typeof(Harmony).Assembly.Location);
        using var metadata = new MetadataLoadContext(new ModResolver(paths));
        CheckMod("Talking", "3265662295/1.7/Assemblies/TalkingIsntEverything.dll");
        CheckMod("PrisonerInteractions", "2841231775/1.7/Assemblies/CustomPrisonerInteractions.dll");
        CheckMod("KeepConverting", "3461478214/1.7/Assemblies/KeepConverting.dll");
        CheckMod("UsefulTerror", "2636462610/1.6/Assemblies/UsefulTerror.dll");
        CheckMod("Construction", "2202185773/v1.7/Assemblies/SmarterConstruction.dll");
        CheckMod("Deconstruction", "3261302741/1.7/Assemblies/SmartDeconstruct.dll");
        CheckMod("MintMenus", "1446523594/1.7/Assemblies/DubsMintMenus.dll");
        CheckMod("MintMinimap", "1662119905/1.7/Assemblies/DubsMintMinimap.dll");
        CheckMod("Cleaning", "3586697885/1.6/Assemblies/CleaningAreaRelaunched.dll");
        CheckMod("Animals", "3245454244/v1.7/Assemblies/AnimalsAreFunContinued.dll");
        CheckMod("AlmostThere", "3515165298/1.6/Assemblies/AT1.6.dll");
        CheckMod("Hauling", "1279012058/1.6/Assemblies/PickUpAndHaul.dll");
        CheckMod("CommonSense", "1561769193/1.7/Assemblies/CommonSense.dll");
        CheckMod("Keyz", "3524716849/1.7/Assemblies/KeyzAllowUtilities.dll");
        CheckMod("BetterSliders", "3663410182/1.7/Assemblies/BetterSliders.dll");
        CheckMod("Yart", "3745434121/1.7/Assemblies/YART.dll");
        CheckMod("SearchAndDestroy", "3232242247/1.7/Assemblies/SearchAndDestroy.dll");
        CheckMod("Numbers", "1414302321/1.6/Assemblies/Numbers.dll");
        CheckMod("PartyCauses", "3504909699/1.7/Assemblies/MeaningfulParties.dll");
        CheckMod("DiseaseHistory", "3659005144/Assemblies/DiseaseImmunityProgressTracker.dll");
        CheckMod("SensibleBeds", "3328702448/1.6/Assemblies/SensibleBedOwnership.dll");
        CheckMod("DefensivePositions", "3550360467/1.6/Assemblies/DefensivePositions.dll");
        CheckMod("Pharmacist", "3527418098/1.7/Assemblies/PharmacistReprescribed.dll");
        CheckMod("ForcedRearmament", "3232549170/1.7/Assemblies/Forced Rearmament.dll");
        CheckMod("MealsOnWheels", "3538082807/1.7/Assemblies/Meals_On_Wheels.dll");
        CheckMod("SettlementInventory", "2083067219/1.7/Assemblies/SettlementInventory.dll");
        CheckMod("NiceInventory", "3609897594/1.7/Assemblies/NiceInventoryTab.dll");
        CheckMod("NiceBillExpansion", "3721023311/1.7/Assemblies/NiceBillTabExpansion.dll");
        CheckMod("NiceBills", "3520130671/1.7/Assemblies/NiceBillTab.dll");
        CheckMod("OverWall", "3764198254/Assemblies/OverWallCoolerVent.dll");
        CheckMod("InsideZone", "3721183728/Assemblies/InsideZone.dll");
        CheckMod("GraphicChairs", "2982680251/1.6/Assemblies/DoubleGraphicLayer.dll");
        CheckMod("ArchitectOptimizer", "3697920753/1.7/Assemblies/ArchitectMenuOptimizer.dll");
        var defInfos = mp.GetType("Multiplayer.Client.MultiplayerData", true).GetField("localDefInfos");
        defInfos.SetValue(null, Activator.CreateInstance(defInfos.FieldType));
        CheckMod("MeatPolicy", "2542931556/1.7/Assemblies/AlienMeatTest.dll");
        if (!((IDictionary)defInfos.GetValue(null)).Contains("OptimizationMeats"))
            throw new Exception("Missing meat policy in the join checks");
        CheckMeatRules(mp.GetType("Multiplayer.Client.ModCompat.MeatPolicy", true));
        CheckMod("SmartSpeed", "1504723424/1.7/Assemblies/SmartSpeed.dll");

        void CheckMod(string name, string file)
        {
            // Only trusted Multiplayer code executes. Never give these paths to the runtime assembly resolver.
            var mod = metadata.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(mods, file)));
            using var pe = new PEReader(File.OpenRead(mod.Location));
            var reader = pe.GetMetadataReader();
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var resolve = mp.GetType("Multiplayer.Client.ModCompat." + name, true).GetMethod(name is "Talking" or "PrisonerInteractions" ? "Plan" : "Resolve", flags);
            if (name is "MintMenus" or "SearchAndDestroy")
            {
                string title = name == "MintMenus" ? "Mint Menus" : "Search and Destroy";
                try
                {
                    resolve.Invoke(null, [mp]);
                    throw new Exception(name + " accepted an unreviewed module");
                }
                catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException error &&
                    error.Message.Contains("Unreviewed " + title)) { }
            }
            if (name == "Numbers")
            {
                var helper = mod.GetType("Numbers.Numbers", true).GetMethod("SodThisImOut", flags | BindingFlags.Public);
                var call = new CodeInstruction(OpCodes.Callvirt, helper);
                var fix = resolve.DeclaringType.GetMethod("FixCall", flags);
                var patched = (IEnumerable<CodeInstruction>)fix.Invoke(null, [new[] { call }]);
                if (patched.Single().opcode != OpCodes.Call) throw new Exception("Numbers pawn label call wasn't corrected");
            }
            var plan = resolve.Invoke(null, [mod]);
            if (name == "SearchAndDestroy") CheckSearchOrders(plan, resolve.DeclaringType);
            var targets = (IEnumerable)plan.GetType().GetField("targets", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plan);
            if (name == "Keyz")
            {
                var sync = (MethodInfo)plan.GetType().GetField("sync", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plan);
                var setter = mod.GetType("KeyzAllowUtilities.PartyHunt")?.GetMethod("SetEnabled");
                if (sync != setter) throw new Exception("Party Hunt toggle isn't synchronized");
            }
            var rewrite = plan.GetType().GetMethod("Rewrite", flags);
            foreach (var target in targets)
            {
                var method = (MethodInfo)target.GetType().GetProperty("method").GetValue(target);
                var reads = (Array)target.GetType().GetProperty("reads").GetValue(target);
                var fields = reads.Cast<object>().Select(r => (FieldInfo)r.GetType().GetProperty("field").GetValue(r))
                    .ToDictionary(f => f.MetadataToken);
                var il = method.Module.Assembly == mod ? Instructions(method, fields, reader).ToList() : [];
                var original = il.Select(c => (c.opcode, c.operand)).ToArray();
                var result = (List<CodeInstruction>)rewrite.Invoke(null, [target, il]);
                Console.WriteLine($"COMPAT {name} {method.Name}: {result.Count - il.Count} insertions, {il.Where((c,i) => (c.opcode, c.operand) != original[i]).Count()} replacements");
            }
        }
    }

    private static void CheckMeatRules(Type hooks)
    {
        var rules = AccessTools.Method(hooks, "Rules");
        var type = rules.GetParameters()[0].ParameterType.GetGenericArguments()[0];
        object Race(string name, string output, string label)
        {
            var def = RuntimeHelpers.GetUninitializedObject(type);
            var meat = RuntimeHelpers.GetUninitializedObject(type);
            var field = type.GetField("race");
            var race = RuntimeHelpers.GetUninitializedObject(field.FieldType);
            field.SetValue(def, race);
            type.GetField("defName").SetValue(def, name);
            type.GetField("label").SetValue(def, label);
            type.GetField("defName").SetValue(meat, output);
            field.FieldType.GetField("meatDef").SetValue(race, meat);
            return def;
        }

        var defs = Array.CreateInstance(type, 2);
        defs.SetValue(Race("Pig", "Meat_Cow", "cerdo"), 0);
        defs.SetValue(Race("Deer", "Meat_Cow", "venado"), 1);
        var result = (string[])rules.Invoke(null, [defs]);
        if (!result.SequenceEqual(["Deer=Meat_Cow", "Pig=Meat_Cow"]))
            throw new Exception("Meat policy depends on display labels or load order");
        var expanded = Array.CreateInstance(type, 4);
        defs.CopyTo(expanded, 0);
        foreach (var name in new[] { "Dryad_Basic", "Corpse_Dryad_Basic" })
        {
            var dryad = Race(name, "Meat_Cow", name);
            var race = type.GetField("race").GetValue(dryad);
            var animal = race.GetType().GetField("animalType");
            animal.SetValue(race, Enum.Parse(animal.FieldType, "Dryad"));
            expanded.SetValue(dryad, name == "Dryad_Basic" ? 2 : 3);
        }
        var legacy = AccessTools.Method(hooks, "WithoutDryads").Invoke(null, [expanded]);
        if (!result.SequenceEqual((string[])rules.Invoke(null, [legacy])))
            throw new Exception("Pre-Ideology meat rules must omit only dryads and their corpses");
        Console.WriteLine("CHECK MeatPolicy compares sorted race and meat def names");
    }

    private sealed class PawnData
    {
        public bool Enabled = false;
    }

    private static void CheckSearchOrders(object plan, Type hooks)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var sync = (MethodInfo)plan.GetType().GetField("sync", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plan);
        if (sync != hooks.GetMethod("SetEnabled", flags) || !sync.IsStatic ||
            !sync.GetParameters().Select(p => p.ParameterType.FullName).SequenceEqual(["Verse.Pawn", "System.Boolean", "System.Boolean"]))
            throw new Exception("Missing synchronized pawn, desired state and weapon mode");

        var field = hooks.GetField("enabled", flags);
        var original = field.GetValue(null);
        var records = new Dictionary<int, PawnData>();
        bool Change(int id, bool value) => (bool)hooks.GetMethod("Change", flags).Invoke(null, [records, id, value]);
        bool Read(int id) => ((PawnData)hooks.GetMethod("Lookup", flags).Invoke(null, [records, id])).Enabled;
        try
        {
            field.SetValue(null, typeof(PawnData).GetField(nameof(PawnData.Enabled)));
            if (Read(1) || Read(2) || Change(1, false) || records.Count != 0 ||
                !Change(1, true) || Change(1, true) || !Read(1) || Read(2) || records.Count != 1 ||
                !Change(2, true) || !Change(1, false) || Change(1, false) || Read(1) || !Read(2))
                throw new Exception("Search and Destroy reads or duplicate orders mutated pawn state");
            Console.WriteLine("CHECK SearchAndDestroy read-only lookup and idempotent per-pawn orders");
        }
        finally
        {
            field.SetValue(null, original);
            hooks.GetField("inactive", flags).SetValue(null, null);
        }
    }

    private static string Member(MetadataReader reader, int token)
    {
        EntityHandle handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.MethodSpecification)
            handle = reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            var type = reader.GetTypeDefinition(method.GetDeclaringType());
            return $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}.{reader.GetString(method.Name)}";
        }
        if (handle.Kind != HandleKind.MemberReference) return null;
        var member = reader.GetMemberReference((MemberReferenceHandle)handle);
        if (member.Parent.Kind != HandleKind.TypeReference) return null;
        var parent = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
        return $"{reader.GetString(parent.Namespace)}.{reader.GetString(parent.Name)}.{reader.GetString(member.Name)}";
    }

    private static readonly Dictionary<ushort, OpCode> opcodes = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)).ToDictionary(op => (ushort)op.Value);

    private static IEnumerable<CodeInstruction> Instructions(MethodInfo method, Dictionary<int, FieldInfo> fields, MetadataReader reader)
    {
        var bytes = method.GetMethodBody().GetILAsByteArray();
        for (int i = 0; i < bytes.Length;)
        {
            ushort code = bytes[i++];
            if (code == 0xfe) code = (ushort)(0xfe00 | bytes[i++]);
            var op = opcodes[code];
            object operand = null;
            if (op.OperandType is OperandType.InlineField or OperandType.InlineMethod)
            {
                int token = BitConverter.ToInt32(bytes, i);
                operand = fields.TryGetValue(token, out var field) ? field : Member(reader, token);
            }
            yield return new CodeInstruction(op, operand);
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => checked(4 + 4 * BitConverter.ToInt32(bytes, i)),
                _ => 4
            };
        }
    }
}
