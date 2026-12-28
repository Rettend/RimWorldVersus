using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch]
static class AlliedBills
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Bill_Production), nameof(Bill_Production.ShouldDoNow));
        yield return AccessTools.Method(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted));
    }

    static void Prefix(Bill_Production __instance, ref (FactionMapScope scope, bool paused) __state)
    {
        if (!PlayerRelations.Active || __instance.billStack?.billGiver is not Building { Spawned: true } table ||
            table.Faction == Faction.OfPlayer || !PlayerRelations.Player(table.Faction)) return;
        __state = (new FactionMapScope(table.Map, table.Faction), __instance.paused);
    }

    static void Finalizer(Bill_Production __instance, (FactionMapScope scope, bool paused) __state)
    {
        if (__state.scope == null) return;
        __state.scope.Dispose();
        if (Multiplayer.InInterface) __instance.paused = __state.paused;
    }

    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.IsZoneValid))]
    static class Stockpiles
    {
        static bool Prefix(Bill_Production __instance, Zone_Stockpile zone, ref bool __result)
        {
            if (!PlayerRelations.Active || zone == null || __instance.Map is not { } map ||
                zone.zoneManager == map.zoneManager) return true;
            __result = map.haulDestinationManager.AllGroupsListForReading.Contains(zone.GetSlotGroup());
            return false;
        }
    }

    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted))]
    static class Notice
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Messages) &&
                    method.Name == nameof(Messages.Message))
                    instruction.operand = AccessTools.Method(typeof(Notice), nameof(Complete));
                yield return instruction;
            }
        }

        static void Complete(string text, LookTargets targets, MessageTypeDef type, bool historical)
        {
            if (!PlayerRelations.Active || Multiplayer.RealPlayerFaction == Faction.OfPlayer)
                Messages.Message(text, targets, type, historical);
        }
    }
}
