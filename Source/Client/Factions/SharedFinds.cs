using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

namespace Multiplayer.Client.Factions;

// The host can choose one grav engine, anima tree and exostrider wreck for the whole game.
internal static class SharedFinds
{
    internal static bool Active => PlayerRelations.Active && Multiplayer.GameComp.sharedFinds;

    internal static bool EngineTaken()
    {
        foreach (var quest in Find.QuestManager.QuestsListForReading)
            if (Offers(quest)) return true;

        if (Find.CurrentGravship != null) return true;
        var held = new List<Thing>();
        foreach (var map in Find.Maps)
        {
            if (map.listerThings.AnyThingWithDef(ThingDefOf.GravEngine)) return true;
            ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForDef(ThingDefOf.GravEngine.minifiedDef), held);
            if (held.Count > 0) return true;
        }
        foreach (var worldObject in Find.WorldObjects.AllWorldObjects)
            if (worldObject is not MapParent && worldObject is IThingHolder holder &&
                ThingOwnerUtility.GetAllThingsRecursively(holder).Exists(t => t.GetInnerIfMinified().def == ThingDefOf.GravEngine))
                return true;
        return false;
    }

    static bool Offers(Quest quest) =>
        !quest.Historical && (quest.root == QuestScriptDefOf.MechanoidSignal || quest.root == QuestScriptDefOf.GravshipWreckage);
}

[HarmonyPatch(typeof(QuestNode_Root_Gravship_Wreckage), nameof(QuestNode.TestRunInt))]
static class SharedWreckage
{
    static void Postfix(ref bool __result)
    {
        if (__result && SharedFinds.Active && SharedFinds.EngineTaken()) __result = false;
    }
}
