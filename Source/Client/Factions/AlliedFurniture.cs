using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Util;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(FactionUtility), nameof(FactionUtility.IsPoliticallyProper))]
static class AlliedFurniture
{
    static void Postfix(Thing thing, Pawn pawn, ref bool __result)
    {
        if (!__result && thing is not Building_Grave)
            __result = thing is Building_Bed bed ? AlliedBeds.Guest(bed, pawn) :
                PlayerRelations.Allied(pawn.Faction, thing.Faction);
    }

    [HarmonyPatch]
    static class Seating
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return MpMethodUtil.GetLocalFunc(typeof(Toils_Ingest), nameof(Toils_Ingest.TryFindChairOrSpot),
                localFunc: "BaseChairValidator");
            yield return MpMethodUtil.GetLocalFunc(typeof(JoyGiver_ViewArt), nameof(JoyGiver_ViewArt.TryGiveJob),
                localFunc: "Validator");
        }

        static Faction Owner(Thing t) => t is not Pawn && PlayerRelations.Allied(Faction.OfPlayer, t.Faction)
            ? Faction.OfPlayer : t.Faction;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var faction = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Faction));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(faction))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(Seating), nameof(Owner));
                }
                yield return instruction;
            }
        }
    }
}
