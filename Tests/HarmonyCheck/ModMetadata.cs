using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using HarmonyLib;

internal static class ModMetadata
{
    internal static void Check(Assembly mp, string references, string mods)
    {
        var paths = Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll")
            .Concat(new[] { "Assembly-CSharp.dll", "UnityStubs.dll" }.Select(file => Path.GetFullPath(Path.Combine(references, file))))
            .Append(typeof(Harmony).Assembly.Location);
        using var metadata = new MetadataLoadContext(new PathAssemblyResolver(paths));
        CheckMod("Construction", "2202185773/v1.7/Assemblies/SmarterConstruction.dll");
        CheckMod("Deconstruction", "3261302741/1.7/Assemblies/SmartDeconstruct.dll");
        CheckMod("CommonSense", "1561769193/1.7/Assemblies/CommonSense.dll");

        void CheckMod(string name, string file)
        {
            // Only trusted Multiplayer code executes. Never give these paths to the runtime assembly resolver.
            var mod = metadata.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(mods, file)));
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var resolve = mp.GetType("Multiplayer.Client.ModCompat." + name, true).GetMethod("Resolve", flags);
            var plan = resolve.Invoke(null, [mod]);
            var targets = (IEnumerable)plan.GetType().GetField("targets", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plan);
            var rewrite = plan.GetType().GetMethod("Rewrite", flags);
            foreach (var target in targets)
            {
                var method = (MethodInfo)target.GetType().GetProperty("method").GetValue(target);
                var reads = (Array)target.GetType().GetProperty("reads").GetValue(target);
                var fields = reads.Cast<object>().Select(r => (FieldInfo)r.GetType().GetProperty("field").GetValue(r))
                    .ToDictionary(f => f.MetadataToken);
                var il = Instructions(method, fields).ToList();
                var result = (List<CodeInstruction>)rewrite.Invoke(null, [target, il]);
                Console.WriteLine($"COMPAT {name} {method.Name}: {result.Count - il.Count} field filters");
            }
        }
    }

    private static readonly Dictionary<ushort, OpCode> opcodes = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)).ToDictionary(op => (ushort)op.Value);

    private static IEnumerable<CodeInstruction> Instructions(MethodInfo method, Dictionary<int, FieldInfo> fields)
    {
        var bytes = method.GetMethodBody().GetILAsByteArray();
        for (int i = 0; i < bytes.Length;)
        {
            ushort code = bytes[i++];
            if (code == 0xfe) code = (ushort)(0xfe00 | bytes[i++]);
            var op = opcodes[code];
            yield return new CodeInstruction(op, op.OperandType == OperandType.InlineField
                ? fields.GetValueOrDefault(BitConverter.ToInt32(bytes, i)) : null);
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