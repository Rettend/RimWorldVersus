using HarmonyLib;
using Verse;

namespace Multiplayer.Client.Patches;

[HarmonyPatch(typeof(GameInitData), MethodType.Constructor)]
static class DefaultMapSize
{
    const int Size = 300;

    static void Postfix(GameInitData __instance) => __instance.mapSize = Size;
}
