using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using MpClient = Multiplayer.Client.Multiplayer;

// Preserve this namespace: native saves name VersusStartingSuppliesPodInfo by
// its full type name, including saves made while it lived in the separate mod.
namespace RimWorldVersus
{
    internal static class VersusStartingSupplies
    {
        [ThreadStatic]
        private static Faction arrivalFaction;

        [ThreadStatic]
        private static HashSet<Thing> immediateSupplies;

        internal static Faction OwnerFor(Thing thing) =>
            (thing.ParentHolder as VersusStartingSuppliesPodInfo)?.startingFaction ??
            (immediateSupplies?.Contains(thing) == true ? arrivalFaction : null);

        // Only the native initial arrival of this exact scenario definition.
        // No label matching, load-time repair, or map-wide un-forbidding.
        internal static void DropStartingGroups(IntVec3 dropCenter, Map map,
            List<List<Thing>> thingsGroups, int openDelay, bool instaDrop, bool leaveSlag,
            bool canRoofPunch, bool forbid, bool allowFogged, bool canTransfer, Faction faction)
        {
            Faction previous = arrivalFaction;
            HashSet<Thing> previousSupplies = immediateSupplies;
            Scenario scenario = DefDatabase<ScenarioDef>.GetNamedSilentFail("VersusCrashlanded")?.scenario;
            arrivalFaction = Find.GameInitData != null && scenario != null &&
                ReferenceEquals(Find.Scenario, scenario) ? Faction.OfPlayer : null;
            immediateSupplies = null;
            try
            {
                if (arrivalFaction != null)
                {
                    forbid = false;
                    immediateSupplies = new HashSet<Thing>();
                    foreach (List<Thing> group in thingsGroups)
                        foreach (Thing thing in group)
                            if (!(thing is Pawn))
                            {
                                immediateSupplies.Add(thing);
                                thing.SetForbidden(false, warnOnFail: false);
                            }
                }

                DropPodUtility.DropThingGroupsNear(dropCenter, map, thingsGroups, openDelay,
                    instaDrop, leaveSlag, canRoofPunch, forbid, allowFogged, canTransfer, faction);
            }
            finally
            {
                arrivalFaction = previous;
                immediateSupplies = previousSupplies;
            }
        }

        internal static ActiveTransporterInfo CreatePodInfo() => arrivalFaction == null
            ? new ActiveTransporterInfo()
            : new VersusStartingSuppliesPodInfo { startingFaction = arrivalFaction };

        internal static void AllowPlacedSupply(Thing thing, Faction faction)
        {
            if (faction == null || thing == null || !thing.Spawned || thing.def.category != ThingCategory.Item)
                return;

            // MP intentionally skips automatic allowance inside active pods.
            // SetForbidden must run after spawning, in the starter owner's context.
            bool multiplayer = MpClient.Client != null;
            if (multiplayer)
                thing.Map.PushFaction(faction, force: true);
            try
            {
                thing.SetForbidden(false, warnOnFail: false);
            }
            finally
            {
                if (multiplayer)
                    thing.Map.PopFaction();
            }
        }
    }

    // Native pod contents are deep-saved. Keep the owner marker with the initial
    // kit so saving/joining before landing does not create client-local state.
    // Reimplement IExposable because ActiveTransporterInfo.ExposeData is nonvirtual.
    public sealed class VersusStartingSuppliesPodInfo : ActiveTransporterInfo, IExposable
    {
        public Faction startingFaction;

        public new void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref startingFaction, "versusStartingFaction");
        }
    }

    [HarmonyPatch(typeof(ScenPart_PlayerPawnsArriveMethod), "DoDropPods")]
    internal static class VersusStartingSuppliesArrivalPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo original = AccessTools.Method(typeof(DropPodUtility), nameof(DropPodUtility.DropThingGroupsNear));
            MethodInfo replacement = AccessTools.Method(typeof(VersusStartingSupplies), nameof(VersusStartingSupplies.DropStartingGroups));
            int matches = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(original))
                {
                    instruction.operand = replacement;
                    matches++;
                }
                yield return instruction;
            }
            if (matches != 1)
                throw new InvalidOperationException("Versus starting-supply arrival call was not found exactly once.");
        }
    }

    [HarmonyPatch(typeof(DropPodUtility), nameof(DropPodUtility.DropThingGroupsNear))]
    internal static class VersusStartingSuppliesPodPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            ConstructorInfo original = AccessTools.Constructor(typeof(ActiveTransporterInfo), Type.EmptyTypes);
            MethodInfo replacement = AccessTools.Method(typeof(VersusStartingSupplies), nameof(VersusStartingSupplies.CreatePodInfo));
            int matches = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Newobj && Equals(instruction.operand, original))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    matches++;
                }
                yield return instruction;
            }
            if (matches != 1)
                throw new InvalidOperationException("Versus starting-supply pod constructor was not found exactly once.");
        }
    }

    // This callback receives only a newly spawned stack, not an existing stack
    // that absorbed items. Capture its owner before spawning detaches the source
    // from its pod. It also handles every split of oversized steel/wood stacks.
    [HarmonyPatch(typeof(GenPlace), "SplitAndSpawnOneStackOnCell")]
    internal static class VersusStartingSuppliesPlacementPatch
    {
        private static void Prefix(Thing thing, out Faction __state)
        {
            __state = VersusStartingSupplies.OwnerFor(thing);
        }

        private static void Postfix(Thing resultingThing, Faction __state)
        {
            VersusStartingSupplies.AllowPlacedSupply(resultingThing, __state);
        }
    }

    // Do not merge an initial pod's kit into pre-existing map loot: allowing that
    // combined stack would also allow items that were never starting supplies.
    [HarmonyPatch(typeof(Thing), nameof(Thing.CanStackWith))]
    internal static class VersusStartingSuppliesStackPatch
    {
        private static void Postfix(Thing __instance, Thing other, ref bool __result)
        {
            if (__result && ((__instance.Spawned && VersusStartingSupplies.OwnerFor(other) != null) ||
                (other.Spawned && VersusStartingSupplies.OwnerFor(__instance) != null)))
                __result = false;
        }
    }
}
