using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(Faction), nameof(Faction.Notify_RelationKindChanged))]
internal static class FactionQuestSignals
{
    internal static Faction Owner(string tag, List<Quest> quests)
    {
        if (tag == null || !tag.StartsWith("Quest", StringComparison.Ordinal)) return null;
        int dot = tag.IndexOf('.');
        if (dot <= 5 || !int.TryParse(tag.AsSpan(5, dot - 5), out int id)) return null;
        foreach (var quest in quests)
            if (quest.id == id && quest.TryGetPlayerFaction(out var owner)) return owner;
        return null;
    }

    internal static List<string> ForPlayer(List<string> tags, Faction player, List<Quest> quests) =>
        tags.FindAll(tag => Owner(tag, quests) is not { } owner || owner == player);

    internal static List<string> Filter(List<string> tags, Faction player) =>
        tags == null || !PlayerRelations.Active || !PlayerRelations.Player(player) ? tags :
            ForPlayer(tags, player, Find.QuestManager.QuestsListForReading);

    static List<Site> Sites(List<Site> sites, Faction player)
    {
        if (!PlayerRelations.Active || !PlayerRelations.Player(player)) return sites;
        var quests = Find.QuestManager.QuestsListForReading;
        return sites.FindAll(site => !site.factionMustRemainHostile || site.HasMap ||
            !(site.questTags?.Exists(tag => Owner(tag, quests) is { } owner && owner != player) == true ||
              quests.Exists(q => !q.Historical && q.TryGetPlayerFaction(out var faction) && faction != player &&
                                 q.QuestLookTargets.Contains(site))));
    }

    static void Prefix(Faction other, out bool __state)
    {
        __state = PlayerRelations.Active && PlayerRelations.Player(other) && other != Faction.OfPlayer;
        if (__state) FactionExtensions.PushFaction(null, other, force: true);
    }

    static void Finalizer(bool __state)
    {
        if (__state) FactionExtensions.PopFaction();
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var sites = AccessTools.PropertyGetter(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Sites));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.LoadsField(AccessTools.Field(typeof(Faction), nameof(Faction.questTags))))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FactionQuestSignals), nameof(Filter)));
            }
            if (!instruction.Calls(sites)) continue;
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FactionQuestSignals), nameof(Sites)));
        }
    }
}

[HarmonyPatch]
static class ArrestQuestTags
{
    static readonly FieldInfo tags = AccessTools.Field(typeof(Faction), nameof(Faction.questTags));

    static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(JobDriver_TakeToBed))
        .Single(m => m.Name.Contains("MakeNewToils") && m.GetMethodBody() != null &&
            PatchProcessor.ReadMethodBody(m).Any(i => Equals(i.Value, tags)));

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.LoadsField(tags)) continue;
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ArrestQuestTags), nameof(Filter)));
        }
    }

    static List<string> Filter(List<string> tags, JobDriver_TakeToBed job) =>
        FactionQuestSignals.Filter(tags, job.pawn.Faction);
}

[HarmonyPatch]
static class ConstructionQuestTags
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Frame), nameof(Frame.CompleteConstruction));
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(GenConstruct)))
            if (method.Name.StartsWith("PlaceBlueprintFor", StringComparison.Ordinal))
                yield return method;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var tags = AccessTools.Field(typeof(Faction), nameof(Faction.questTags));
        foreach (var instruction in instructions)
        {
            if (instruction.LoadsField(tags))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(ConstructionQuestTags), nameof(Filter));
            }
            yield return instruction;
        }
    }

    static List<string> Filter(Faction faction) => FactionQuestSignals.Filter(faction.questTags, faction);
}
