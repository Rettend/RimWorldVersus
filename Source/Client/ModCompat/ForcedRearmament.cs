using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal static class ForcedRearmament
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string giver = "seekiworks_ForcedRearmament.JobGiver_PickupAndEquipDroppedWeapon";
        var plan = new ModPatches(assembly, typeof(ForcedRearmament));
        void Stable(string method, string signature) => plan.Add(giver, method, signature, change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "System.Object.GetHashCode", 1,
                AccessTools.Method(typeof(ForcedRearmament), nameof(Hash))));
        Stable("GetLastTryTick", "Int32(Pawn)");
        Stable("SetLastTryTick", "Void(Pawn,Int32)");
        plan.Add(giver, "TryGiveJob", "Job(Pawn)", postfix: nameof(CheckStock));
        return plan;
    }

    private static int Hash(string key) => Multiplayer.Client == null ? key.GetHashCode() : GenText.StableStringHash(key);

    private static void CheckStock(Pawn __0, ref Job __result)
    {
        if (Multiplayer.Client == null || __result == null) return;
        if (__0.Faction != RimWorld.Faction.OfPlayer || !ColonyStock.Available(__result.targetA.Thing))
            __result = null;
    }
}
