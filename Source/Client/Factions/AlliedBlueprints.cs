using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class AlliedBlueprints
{
    static readonly Dictionary<(Graphic, Color), Graphic> graphics = new();

    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Thing), nameof(Thing.Print));
        yield return AccessTools.Method(typeof(Thing), nameof(Thing.DrawAt));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var graphic = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Graphic));
        foreach (var code in instructions)
        {
            yield return code;
            if (!code.Calls(graphic)) continue;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return CodeInstruction.Call(typeof(AlliedBlueprints), nameof(ForDrawing));
        }
    }

    static Graphic ForDrawing(Graphic original, Thing thing)
    {
        if (thing is not Blueprint || !PlayerRelations.Active ||
            !PlayerRelations.Allied(Multiplayer.RealPlayerFaction, thing.Faction)) return original;
        var color = thing.Faction.Color;
        if (graphics.TryGetValue((original, color), out var tinted)) return tinted;
        var source = original is Graphic_Linked linked ? linked.SubGraphic : original;
        if (source is Graphic_RandomRotated rotated) source = rotated.SubGraphic;
        var tint = OrderColor.Readable(color, source.Color.a);
        // Graphic_Random.Shader picks a random material.
        var shader = source.data?.shaderType?.Shader ?? ShaderDatabase.Cutout;
        return graphics[(original, color)] = original.GetColoredVersion(shader, tint, source.ColorTwo);
    }
}

[HarmonyPatch]
static class AlliedFrames
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(Frame), nameof(Frame.CornerMat));
        yield return AccessTools.PropertyGetter(typeof(Frame), nameof(Frame.TileMat));
    }

    static void Postfix(Frame __instance, ref Material __result)
    {
        if (PlayerRelations.Active && PlayerRelations.Allied(Multiplayer.RealPlayerFaction, __instance.Faction))
            __result = OrderColor.Tint(__result, __instance.Faction.Color);
    }
}
