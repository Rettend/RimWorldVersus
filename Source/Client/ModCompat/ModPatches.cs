using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class ModPatches(Assembly assembly, Type hooks)
{
    internal static void Init()
    {
        Install("dhultgren.smarterconstruction", "Smarter Construction", "SmarterConstruction", Construction.Resolve);
        Install("mlie.smarterdeconstructionandmining", "Smarter Deconstruction and Mining", "SmartDeconstruct", Deconstruction.Resolve);
        Install("avilmask.commonsense", "Common Sense", "CommonSense", CommonSense.Resolve);
    }

    private static void Install(string package, string name, string dll, Func<Assembly, ModPatches> resolve)
    {
        var mod = LoadedModManager.RunningModsListForReading.FirstOrDefault(m =>
            string.Equals(m.PackageIdPlayerFacing, package, StringComparison.OrdinalIgnoreCase));
        if (mod == null) return;

        var harmony = new Harmony("rwmt.multiplayer." + package);
        try
        {
            var assembly = mod.assemblies.loadedAssemblies.SingleOrDefault(a => a.GetName().Name == dll)
                ?? throw new MissingMemberException(dll + ".dll");
            var plan = resolve(assembly);
            foreach (var target in plan.targets.Where(t => t.reads.Length > 0))
                Rewrite(target, PatchProcessor.GetOriginalInstructions(target.method));

            if (plan.sync != null)
            {
                if (Sync.methodBaseToInternalId.ContainsKey(plan.sync))
                    throw new InvalidOperationException($"{plan.sync.Name} is already synchronized");
                new SyncMethod(plan.sync.DeclaringType, null, plan.sync, null).Validate();
            }

            foreach (var target in plan.targets)
            {
                if (target.reads.Length > 0) replacements.Add(target.method, target);
                harmony.Patch(target.method, Patch(target.prefix), Patch(target.postfix),
                    target.reads.Length > 0 ? new HarmonyMethod(typeof(ModPatches), nameof(Transpile)) : null,
                    Patch(target.finalizer));
            }
            if (plan.sync != null) Sync.RegisterSyncMethod(plan.sync);
        }
        catch (Exception e)
        {
            harmony.UnpatchAll(harmony.Id);
            Multiplayer.loadingErrors = true;
            Log.Error($"Multiplayer: {name} compatibility disabled. {e.GetBaseException().Message}");
        }

        static HarmonyMethod Patch(MethodInfo method) => method == null ? null : new HarmonyMethod(method);
    }

    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
                                          BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    internal record Read(FieldInfo field, int count, MethodInfo filter);
    internal record Target(MethodInfo method, MethodInfo prefix, MethodInfo postfix, MethodInfo finalizer, Read[] reads);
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

    internal void Add(string type, string name, string signature, string prefix = null, string postfix = null,
        string finalizer = null, params Read[] reads)
    {
        var method = assembly.GetType(type, true).GetMethods(Declared).SingleOrDefault(m =>
            m.Name == name && Signature(m) == signature) ?? throw new MissingMethodException(type, name + " " + signature);
        targets.Add(new Target(method, Hook(prefix), Hook(postfix), Hook(finalizer), reads));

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
        return result;
    }
}