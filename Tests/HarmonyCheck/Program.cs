using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using HarmonyLib;
using Mono.Cecil;

if (args.Length is < 2 or > 3)
    throw new ArgumentException("Expected: <mod output/1.7> <game references> [staged Mods directory | --alliances]");

var dirs = new[] { args[0] + "/AssembliesCustom", args[0] + "/Assemblies", args[1] };
AssemblyLoadContext.Default.Resolving += (_, name) => dirs.Select(d => Path.Combine(d, name.Name + ".dll"))
    .Where(File.Exists).Select(Assembly.LoadFrom).FirstOrDefault();
var game = Assembly.LoadFrom(dirs[2] + "/Assembly-CSharp.dll");
var mp = LoadMultiplayer();
var flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
var get = typeof(Harmony).Assembly.GetTypes().SelectMany(t => t.GetMethods(flags))
    .Single(m => m.Name == "GetOriginalMethod" && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(HarmonyMethod));
game.GetType("Verse.GenTypes").GetField("allTypesCached", flags).SetValue(null, game.GetTypes().Concat(mp.GetTypes()).ToList());
mp.GetType("Multiplayer.Client.Util.TypeCache").GetMethod("CacheTypeHierarchy", flags).Invoke(null, []);

foreach (var type in mp.GetTypes().Concat(Assembly.LoadFrom(dirs[1] + "/MultiplayerLoader.dll").GetTypes()))
{
    if (!type.IsDefined(typeof(HarmonyPatch))) continue;
    if (type.Name is "HugsLib_OverrideConfigsPatch" or "VisibleWealthOwnedFloors" or "ModManagerAddButton")
    {
        Console.WriteLine($"OPTIONAL {type}");
        continue;
    }

    try
    {
        var methods = type.GetMethods(flags);
        var selector = methods.FirstOrDefault(x => x.Name is "TargetMethods" or "TargetMethod" ||
            x.IsDefined(typeof(HarmonyTargetMethod)) || x.IsDefined(typeof(HarmonyTargetMethods)));
        var sub = methods.Where(x => x.IsDefined(typeof(HarmonyPatch))).Select(Original).ToArray();
        var value = sub.Length > 0 ? sub : selector != null ? selector.Invoke(null, []) : Original(type);
        var targets = (value is IEnumerable<MethodBase> seq ? seq : [(MethodBase)value]).ToList();
        if (targets.Count == 0 || targets.Contains(null)) throw new Exception("No target");
        Console.WriteLine($"OK {type.FullName} {targets.Count}");
        foreach (var target in targets)
        {
            Console.WriteLine($"TARGET {type.FullName} {target.DeclaringType.FullName} {target.Name} {target}");
            foreach (var patch in methods.Where(x => x.Name is "Prefix" or "Postfix" or "Finalizer"))
                CheckArguments(type, target, patch);

            foreach (var tr in methods.Where(x => x.Name == "Transpiler" || x.IsDefined(typeof(HarmonyTranspiler))))
                CheckIL(type, target, tr);
        }
    }
    catch (Exception ex) { Fail($"FAIL {type.FullName} {ex.GetBaseException()}"); }
}

var mpPatch = mp.GetType("Multiplayer.Client.MpPatch", true);
var methodProperty = mpPatch.GetProperty("Method");
foreach (var type in mp.GetTypes())
foreach (var patch in type.GetMethods(flags))
foreach (var attr in patch.GetCustomAttributes(mpPatch, false))
{
    try
    {
        var target = (MethodBase)methodProperty.GetValue(attr);
        Console.WriteLine($"MP {type.FullName} {patch.Name} {target.DeclaringType.FullName} {target.Name}");
        if (attr.GetType().Name == "MpTranspiler") CheckIL(type, target, patch);
        else CheckArguments(type, target, patch);
    }
    catch (Exception ex) { Fail($"FAIL {type.FullName} {patch.Name} {ex.GetBaseException()}"); }
}

KitChecks.Check(args[0], args[1]);
ColonyChecks.Quests(game, mp);
AllianceChecks.Items(game, mp);
AllianceChecks.Research(mp);
AllianceChecks.Relations(game, mp);
if (args.Length == 3 && args[2] == "--alliances") return;
if (args.Length == 3) ModMetadata.Check(mp, args[1], args[2]);
MintGear.Check(game, mp);
LongMethods.Check(mp);
var caravan = GrowthSessions.Check(game, mp);
ModPolicies.Check(game, mp, caravan);
CleaningLists.Check(game, mp);

Assembly LoadMultiplayer()
{
    using var resolver = new DefaultAssemblyResolver();
    foreach (var dir in dirs.Append(AppContext.BaseDirectory)) resolver.AddSearchDirectory(dir);
    using var mod = AssemblyDefinition.ReadAssembly(dirs[0] + "/Multiplayer.dll",
        new ReaderParameters { AssemblyResolver = resolver });

    // RimWorld enables WaylithClr.SkipAccessChecks. Grant game access only to the in-memory test copy.
    var module = mod.MainModule;
    var attribute = module.GetType("System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute");
    var ctor = attribute.Methods.Single(m => m.IsConstructor);
    var access = new CustomAttribute(ctor);
    access.ConstructorArguments.Add(new(module.TypeSystem.String, game.GetName().Name));
    mod.CustomAttributes.Add(access);

    using var stream = new MemoryStream();
    mod.Write(stream);
    stream.Position = 0;
    return AssemblyLoadContext.Default.LoadFromStream(stream);
}

void CheckArguments(Type type, MethodBase target, MethodInfo patch)
{
    foreach (var arg in patch.GetParameters())
    {
        if (arg.Name.StartsWith("___") ? AccessTools.Field(target.DeclaringType, arg.Name[3..]) == null :
            !arg.Name.StartsWith("__") && !target.GetParameters().Any(b => b.Name == arg.Name) &&
            !(patch.Name == "Postfix" && patch.ReturnType != typeof(void) && arg.Position == 0) &&
            !arg.IsDefined(typeof(HarmonyArgument)))
            Fail($"ARG {type.FullName} {target.Name} {patch.Name} {arg}");
    }
}

void CheckIL(Type type, MethodBase target, MethodInfo tr)
{
    try
    {
        var il = PatchProcessor.GetOriginalInstructions(target, out ILGenerator gen);
        string Sig(CodeInstruction c) => c.opcode + " " + c.operand;
        var old = il.Select(Sig).ToList();
        var parameters = tr.GetParameters().Select(a => a.ParameterType == typeof(ILGenerator) ? (object)gen :
            typeof(MethodBase).IsAssignableFrom(a.ParameterType) ? target : il).ToArray();
        var output = ((IEnumerable<CodeInstruction>)tr.Invoke(null, parameters)).Select(Sig).ToList();
        var detail = $"{type.FullName} {target.Name} {old.Count} {output.Count}";
        if (output.SequenceEqual(old)) Fail("SAME " + detail);
        else Console.WriteLine("IL " + detail);
    }
    catch (Exception ex) { Fail($"ILFAIL {type.FullName} {target.Name} {ex.GetBaseException()}"); }
}

MethodBase Original(MemberInfo member)
{
    var attr = HarmonyMethod.Merge(member is Type type
        ? HarmonyMethodExtensions.GetFromType(type)
        : HarmonyMethodExtensions.GetFromMethod((MethodInfo)member));
    attr.methodType ??= MethodType.Normal;
    return (MethodBase)get.Invoke(null, [attr]);
}

static void Fail(string message)
{
    Console.WriteLine(message);
    Environment.ExitCode = 1;
}
