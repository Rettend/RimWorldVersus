using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class IdeoOwnership
{
    internal static bool Owns(Ideo ideo, Faction actor)
    {
        return actor != null && ColonyIdeology.Owner(ideo) == actor &&
            Find.IdeoManager.IdeosListForReading.Contains(ideo);
    }

    internal static bool CanReform(Ideo ideo, Faction actor) =>
        Owns(ideo, actor) && ideo.Fluid &&
        ideo.development?.CanReformNow == true;

    internal static bool CanApply(Ideo ideo, Ideo draft, Faction actor)
    {
        if (!CanReform(ideo, actor) || draft == null || draft == ideo ||
            Find.IdeoManager.IdeosListForReading.Contains(draft) ||
            !draft.Fluid || draft.development == null ||
            draft.development.reformCount != ideo.development.reformCount ||
            draft.foundation?.def == null || draft.style == null ||
            draft.PreceptsListForReading == null)
            return false;

        var retained = new HashSet<int>();

        foreach (var precept in draft.PreceptsListForReading)
        {
            if (precept?.def == null || precept.ideo != draft)
                return false;

            if (precept.Id < 0) continue;

            if (!retained.Add(precept.Id) ||
                !ideo.PreceptsListForReading.Exists(p =>
                    p.Id == precept.Id && p.def == precept.def &&
                    p.GetType() == precept.GetType()))
                return false;
        }

        return true;
    }

    // Keep progress made while a reform dialog was open, including assignments and cooldowns.
    static void KeepProgress(Precept old, Precept next)
    {
        if (next is Precept_Role edited && old is Precept_Role current)
            edited.active = current.active;
        switch (next)
        {
            case Precept_RoleSingle role:
                role.chosenPawn = (old as Precept_RoleSingle)?.chosenPawn ?? new IdeoRoleInstance(role);
                break;
            case Precept_RoleMulti multi:
                multi.chosenPawns.Clear();
                multi.chosenPawnsCache.Clear();
                if (old is Precept_RoleMulti prior)
                {
                    multi.chosenPawns.AddRange(prior.chosenPawns);
                    multi.chosenPawnsCache.AddRange(prior.chosenPawnsCache);
                }
                break;
            case Precept_Relic relic:
                relic.generatedRelic = (old as Precept_Relic)?.generatedRelic;
                relic.relicGenerated = old is Precept_Relic { relicGenerated: true };
                break;
            case Precept_Ritual ritual:
                var source = old as Precept_Ritual;
                ritual.activeObligations = source?.activeObligations;
                ritual.completedObligations = source?.completedObligations;
                ritual.lastFinishedTick = source?.lastFinishedTick ?? -1;
                ritual.abilityOnCooldownUntilTick = source?.abilityOnCooldownUntilTick ?? -1;
                break;
        }
    }

    internal static void Rebind(Ideo ideo)
    {
        foreach (var role in ideo.RolesListForReading)
        {
            if (role is Precept_RoleSingle single) single.chosenPawn.sourceRole = role;
            if (role is Precept_RoleMulti multi)
            {
                foreach (var instance in multi.chosenPawns) instance.sourceRole = role;
                foreach (var instance in multi.chosenPawnsCache) instance.sourceRole = role;
            }
            role.FillOrUpdateAbilities();
        }
    }

    internal static void Prepare(Ideo ideo, Ideo draft)
    {
        // Removed roles and changed meme requirements both affect the ability list.
        foreach (var role in ideo.PreceptsListForReading)
            if (role is Precept_Role assigned)
                foreach (var pawn in assigned.ChosenPawns())
                    pawn?.abilities?.Notify_TemporaryAbilitiesChanged();

        foreach (var precept in draft.PreceptsListForReading)
        {
            var old = ideo.PreceptsListForReading.Find(p => p.Id == precept.Id);
            KeepProgress(old, precept);
            if (precept.ID < 0) precept.ID = Find.UniqueIDsManager.GetNextPreceptID();
            if (precept is Precept_Building { presenceDemand: { ID: < 0 } demand })
                demand.ID = Find.UniqueIDsManager.GetNextPresenceDemandID();
        }

        // CopyTo must see the live tracker, including Notify_PreReform changes.
        draft.development = ideo.development;
        draft.initialPlayerIdeo = ideo.initialPlayerIdeo;
        draft.relicsCollected = ideo.relicsCollected;
        draft.createdFromNoExpansionGame = ideo.createdFromNoExpansionGame;
    }
}

[HarmonyPatch(typeof(Ideo), nameof(Ideo.RemovePrecept))]
static class ReformRolePreview
{
    static void Invalidate(Pawn_AbilityTracker abilities)
    {
        if (!Multiplayer.InInterface) abilities.Notify_TemporaryAbilitiesChanged();
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
        instructions.MethodReplacer(AccessTools.Method(typeof(Pawn_AbilityTracker), nameof(Pawn_AbilityTracker.Notify_TemporaryAbilitiesChanged)),
            AccessTools.Method(typeof(ReformRolePreview), nameof(Invalidate)));
}

[HarmonyPatch(typeof(IdeoUIUtility), nameof(IdeoUIUtility.DoFluidIdeo))]
static class OwnedFluidIdeo
{
    static bool CanShowReform(bool ready, Ideo ideo) =>
        ready && (!PlayerRelations.Active ||
            IdeoOwnership.Owns(ideo, Faction.OfPlayer));

    static void Prefix(ref IdeoEditMode editMode)
    {
        if (PlayerRelations.Active && Current.ProgramState == ProgramState.Playing &&
            editMode == IdeoEditMode.Dev)
            editMode = IdeoEditMode.None;
    }

    static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(
            typeof(IdeoDevelopmentTracker),
            nameof(IdeoDevelopmentTracker.CanReformNow));

        var check = AccessTools.Method(
            typeof(OwnedFluidIdeo), nameof(CanShowReform));

        foreach (var instruction in instructions)
        {
            yield return instruction;

            if (!instruction.Calls(getter)) continue;

            yield return new CodeInstruction(OpCodes.Ldarg_2);
            yield return new CodeInstruction(OpCodes.Call, check);
        }
    }
}

[HarmonyPatch(typeof(IdeoUIUtility), nameof(IdeoUIUtility.DoIdeoDetails))]
static class PlayingIdeoDetails
{
    static void Prefix(Ideo ideo, bool reform, ref bool editMode, ref bool allowLoad)
    {
        if (reform || !PlayerRelations.Active || Current.ProgramState != ProgramState.Playing ||
            !Find.IdeoManager.IdeosListForReading.Contains(ideo))
            return;

        editMode = false;
        allowLoad = false;
    }
}

[HarmonyPatch(typeof(IdeoUIUtility), nameof(IdeoUIUtility.DevEditMode), MethodType.Getter)]
static class PlayingIdeoDevEdit
{
    static void Postfix(ref bool __result)
    {
        if (PlayerRelations.Active && Current.ProgramState == ProgramState.Playing)
            __result = false;
    }
}

[HarmonyPatch(typeof(IdeoUIUtility), nameof(IdeoUIUtility.DoDebugButtons))]
static class PlayingIdeoDebugButtons
{
    static bool Prefix() =>
        !PlayerRelations.Active || Current.ProgramState != ProgramState.Playing;
}

[HarmonyPatch(typeof(Ideo), nameof(Ideo.CopyTo))]
static class ReformReferences
{
    static void Prefix(Ideo ideo, ref List<Precept> __state)
    {
        if (Multiplayer.ExecutingCmds && Find.IdeoManager.IdeosListForReading.Contains(ideo))
            __state = new List<Precept>(ideo.PreceptsListForReading);
    }

    // Ongoing ceremonies, relic hunts and generated relics reference the original objects.
    internal static void Retain(Precept original, Precept edited)
    {
        if (original is Precept_Ritual ritual && edited is Precept_Ritual next)
        {
            var active = ritual.activeObligations;
            var completed = ritual.completedObligations;
            var outcome = ritual.outcomeEffect;
            next.CopyTo(ritual);
            ritual.activeObligations = active;
            ritual.completedObligations = completed;
            if (outcome?.def == ritual.outcomeEffect?.def) ritual.outcomeEffect = outcome;
        }
        else edited.CopyTo(original);
        original.ClearTipCache();
    }

    static void Postfix(Ideo ideo, List<Precept> __state)
    {
        if (__state == null) return;
        var precepts = ideo.PreceptsListForReading;
        foreach (var old in __state)
        {
            ScribeUtil.sharedCrossRefs.Unregister(old);
            if (old is not (Precept_Ritual or Precept_Relic)) continue;
            int index = precepts.FindIndex(p => p.Id == old.Id && p.GetType() == old.GetType());
            if (index < 0) continue;
            Retain(old, precepts[index]);
            precepts[index] = old;
        }
        foreach (var precept in precepts) ScribeUtil.sharedCrossRefs.RegisterLoaded(precept);
        ideo.RecachePrecepts();
    }
}

[HarmonyPatch(typeof(Precept_Ritual), nameof(Precept_Ritual.CopyTo))]
static class ReformRitualCopy
{
    static void Postfix(Precept_Ritual __instance, Precept other)
    {
        if (Multiplayer.Client == null || other is not Precept_Ritual copy) return;

        copy.allowOtherInstances = __instance.allowOtherInstances;
        copy.ignoreExtremeTemperatures = __instance.ignoreExtremeTemperatures;
        copy.layerWhitelist = __instance.layerWhitelist == null ? null : new(__instance.layerWhitelist);
        copy.layerBlacklist = __instance.layerBlacklist == null ? null : new(__instance.layerBlacklist);
        copy.cancelIconPathOverride = __instance.cancelIconPathOverride;

        // Vanilla shares the filter and changes its parent even when opening a local preview.
        if (__instance.obligationTargetFilter is { } filter)
        {
            filter.parent = __instance;
            var target = filter.def.GetInstance();
            filter.CopyTo(target);
            target.parent = copy;
            copy.obligationTargetFilter = target;
        }
        if (copy.activeObligations != null)
            foreach (var obligation in copy.activeObligations) obligation.precept = copy;
        if (__instance.completedObligations == null) return;
        copy.completedObligations = [];
        foreach (var obligation in __instance.completedObligations)
        {
            var completed = new RitualObligation();
            obligation.CopyTo(completed);
            completed.precept = copy;
            copy.completedObligations.Add(completed);
        }
    }
}

[HarmonyPatch(typeof(IdeoStyleTracker), nameof(IdeoStyleTracker.CopyTo))]
static class ReformStyleCopy
{
    static bool Prefix(IdeoStyleTracker __instance, IdeoStyleTracker other)
    {
        if (Multiplayer.Client == null || !__instance.NeedToRecacheStyleItems()) return true;
        other.RecalculateAvailableStyleItems();
        other.styleForThingDef.Clear();
        other.styleForThingDef.AddRange(__instance.styleForThingDef);
        return false;
    }

    static void Postfix(IdeoStyleTracker other)
    {
        if (Multiplayer.Client == null) return;
        Detach(other.hairFrequencies);
        Detach(other.beardFrequencies);
        Detach(other.tattooFrequencies);
    }

    static void Detach<T>(DefMap<T, StyleItemSpawningProperties> styles) where T : Def, new()
    {
        foreach (var def in DefDatabase<T>.AllDefsListForReading)
        {
            var value = styles[def];
            styles[def] = new StyleItemSpawningProperties { frequency = value.frequency, gender = value.gender };
        }
    }
}

// Recalculating a preview combines tag weights in place. Never give it the shared def objects.
[HarmonyPatch(typeof(IdeoStyleTracker), nameof(IdeoStyleTracker.RecalculateAvailableStyleItems))]
static class LocalStyleTags
{
    static void Add(List<StyleItemTagWeighted> tags, StyleItemTagWeighted tag) =>
        tags.Add(Multiplayer.Client == null ? tag : new StyleItemTagWeighted(tag.Tag, tag.baseWeight, tag.weightFactor));

    static void AddRange(List<StyleItemTagWeighted> tags, IEnumerable<StyleItemTagWeighted> source)
    {
        foreach (var tag in source) Add(tags, tag);
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(List<StyleItemTagWeighted>) &&
                method.Name is nameof(Add) or nameof(AddRange))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(LocalStyleTags), method.Name);
            }
            yield return instruction;
        }
    }
}
