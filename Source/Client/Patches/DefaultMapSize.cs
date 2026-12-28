using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(GameInitData), MethodType.Constructor)]
static class DefaultMapSize
{
    const int Size = 300;

    static void Postfix(GameInitData __instance) => __instance.mapSize = Size;
}

[HarmonyPatch(typeof(Page_CreateWorldParams), nameof(Page_CreateWorldParams.DoWindowContents))]
static class MapSizeChoice
{
    static readonly (int size, string players)[] Sizes = [(250, "1-2"), (300, "3"), (325, "4"), (350, "5+")];

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        int advanced = list.FindIndex(i => i.opcode == OpCodes.Ldstr && (string)i.operand == "AdvancedSettings");
        int y = list.FindIndex(advanced, i => i.IsLdloc());
        int width = list.FindIndex(y + 1, i => i.IsLdloc());
        int end = list.FindIndex(width, i => i.Calls(AccessTools.Method(typeof(Widgets), nameof(Widgets.EndGroup))));

        list.InsertRange(end,
        [
            new CodeInstruction(list[y].opcode, list[y].operand).MoveLabelsFrom(list[end]),
            new CodeInstruction(list[width].opcode, list[width].operand),
            CodeInstruction.Call(typeof(MapSizeChoice), nameof(Draw))
        ]);
        return list;
    }

    static void Draw(float y, float width)
    {
        if (TutorSystem.TutorialMode) return;

        y += 40f;
        Widgets.Label(new Rect(0f, y, 200f, 30f), "MapSize".Translate());
        if (Widgets.ButtonText(new Rect(200f, y, width, 30f), Label(Find.GameInitData.mapSize)))
            Find.WindowStack.Add(new FloatMenu(Sizes
                .Select(s => new FloatMenuOption(Label(s.size), () => Find.GameInitData.mapSize = s.size)).ToList()));
    }

    static string Label(int size)
    {
        var players = Sizes.FirstOrDefault(s => s.size == size).players;
        return players == null ? $"{size} x {size}" : "MpVersusMapSize".Translate(size, players);
    }
}
