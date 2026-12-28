using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// Share notifications, not incident execution. The normal faction routing still owns
// the original letter; each other map participant gets its own dismissible copy.
static class SharedBattlefieldNotifications
{
    internal sealed class Notice(Map map, TaggedString? label = null, TaggedString? text = null)
    {
        public readonly Map map = map;
        public readonly TaggedString? label = label;
        public readonly TaggedString? text = text;
    }

    internal sealed class RaidNotice(IncidentParms parms)
    {
        public readonly IncidentParms parms = parms;
        public TaggedString? label;
        public TaggedString? text;
    }

    internal static Notice current;
    internal static RaidNotice raid;
    static bool forwarding;

    internal static bool Active => Multiplayer.Client != null && Multiplayer.GameComp.multifaction &&
        (Multiplayer.Ticking || Multiplayer.ExecutingCmds);

    // Deliberately not all ThreatBig/ThreatSmall letters: those also include private
    // pawn events, quests and mod-specific stories. Only verified vanilla producers.
    internal static bool IsPublicIncident(IncidentDef def) => def?.defName switch
    {
        "RaidEnemy" => def.workerClass == typeof(IncidentWorker_RaidEnemy),
        "ManhunterPack" => def.workerClass == typeof(IncidentWorker_AggressiveAnimals),
        "AnimalInsanitySingle" => def.workerClass == typeof(IncidentWorker_AnimalInsanitySingle),
        "AnimalInsanityMass" => def.workerClass == typeof(IncidentWorker_AnimalInsanityMass),
        "Infestation" => def.workerClass == typeof(IncidentWorker_Infestation),
        "DeepDrillInfestation" => def.workerClass == typeof(IncidentWorker_DeepDrillInfestation),
        "DefoliatorShipPartCrash" or "PsychicEmanatorShipPartCrash" => def.workerClass == typeof(IncidentWorker_CrashedShipPart),
        "MechCluster" => def.workerClass == typeof(IncidentWorker_MechCluster),
        "Flashstorm" => def.workerClass == typeof(IncidentWorker_Flashstorm),
        "WastepackInfestation" => def.workerClass == typeof(IncidentWorker_WastepackInfestation),
        "ChimeraAssault" => def.workerClass == typeof(IncidentWorker_ChimeraAssault),
        "OrbitalDebris" => def.workerClass == typeof(IncidentWorker_OrbitalDebris),
        "ColdSnap" => def.workerClass == typeof(IncidentWorker_ColdSnap),
        "HeatWave" => def.workerClass == typeof(IncidentWorker_HeatWave),
        "CropBlight" => def.workerClass == typeof(IncidentWorker_CropBlight),
        "PsychicDrone" => def.workerClass == typeof(IncidentWorker_PsychicDrone),
        "ToxicFallout" or "VolcanicWinter" or "SolarFlare" or "Eclipse" =>
            def.workerClass == typeof(IncidentWorker_MakeGameCondition),
        _ => false
    };

    internal static bool HasPrivateIncidentText(IncidentParms parms) => parms.quest != null ||
        !parms.questTag.NullOrEmpty() || !parms.customLetterLabel.NullOrEmpty() ||
        !parms.customLetterText.NullOrEmpty() || parms.customLetterDef != null;

    internal static Faction[] Participants(Map map)
    {
        if (!Find.Maps.Contains(map) || map.MpComp() is not { } comp)
            return Array.Empty<Faction>();

        // Also used by synchronized letter forwarding: retain deterministic
        // ordering and never reuse a local UI-frame membership cache here.
        return Find.FactionManager.AllFactions
            .Where(f => f.IsPlayer && f != Multiplayer.WorldComp.spectatorFaction &&
                Multiplayer.WorldComp.factionData.ContainsKey(f.loadID) &&
                comp.factionData.ContainsKey(f.loadID) &&
                SharedMapFactionArrival.IsFactionMap(f, map))
            .OrderBy(f => f.loadID).ToArray();
    }

    internal static void Forward(LetterStack stack, Letter letter, string debugInfo, int delayTicks, bool playSound)
    {
        if (!Active || forwarding || current == null || delayTicks != 0 || letter.ID < 0 ||
            letter.GetType() != typeof(StandardLetter) || !letter.CanShowInLetterStack)
            return;

        var original = (StandardLetter)letter;
        if (original.quest != null || original.TimeoutActive)
            return;

        var sourceFaction = Faction.OfPlayer;
        var notice = current;
        var participants = Participants(notice.map);
        if (participants.Length < 2)
            return;

        forwarding = true;
        try
        {
            // Allocate in the same order on every client, including for offline
            // factions. Never branch ID allocation on RealPlayerFaction.
            foreach (var faction in participants)
            {
                if (faction == sourceFaction)
                    continue;

                // LetterStack is global, but its archive is in faction history.
                // Leave map managers untouched: the caller may be ticking a
                // storyteller in a different world-faction context.
                FactionExtensions.PushFaction(null, faction, force: true);
                try
                {
                    var copy = Copy(original, notice.label, notice.text);
                    stack.ReceiveLetter(copy, debugInfo, playSound: playSound);
                }
                finally
                {
                    FactionExtensions.PopFaction();
                }
            }
        }
        finally
        {
            forwarding = false;
        }
    }

    internal static ChoiceLetter Copy(StandardLetter original, TaggedString? label, TaggedString? text)
    {
        var copy = LetterMaker.MakeLetter(label ?? original.Label, text ?? original.Text, original.def,
            original.lookTargets == null ? null : new LookTargets(original.lookTargets.targets),
            original.relatedFaction, hyperlinkThingDefs: original.hyperlinkThingDefs?.ToList());
        copy.title = original.title;
        copy.radioMode = original.radioMode;
        copy.hyperlinkHediffDefs = original.hyperlinkHediffDefs?.ToList();
        return copy;
    }
}

[HarmonyPatch(typeof(IncidentWorker), nameof(IncidentWorker.SendIncidentLetter))]
static class SharedBattlefieldNotificationsIncident
{
    static void Prefix(IncidentParms parms, IncidentDef def, out SharedBattlefieldNotifications.Notice __state)
    {
        __state = SharedBattlefieldNotifications.current;
        SharedBattlefieldNotifications.current = null;
        if (!SharedBattlefieldNotifications.Active || parms.target is not Map map ||
            !SharedBattlefieldNotifications.IsPublicIncident(def) ||
            SharedBattlefieldNotifications.HasPrivateIncidentText(parms))
            return;

        var raid = SharedBattlefieldNotifications.raid;
        if (def.defName == "RaidEnemy")
        {
            // Raid letters append family relationships after their public text.
            // Preserve that on the original only; never share the private appendix.
            if (raid?.parms != parms || !raid.label.HasValue || !raid.text.HasValue)
                return;
            SharedBattlefieldNotifications.current = new(map, raid.label, raid.text);
        }
        else
            SharedBattlefieldNotifications.current = new(map);
    }

    static void Finalizer(SharedBattlefieldNotifications.Notice __state) => SharedBattlefieldNotifications.current = __state;
}

[HarmonyPatch(typeof(IncidentWorker_Raid), nameof(IncidentWorker_Raid.TryExecuteWorker))]
static class SharedBattlefieldNotificationsRaid
{
    static void Prefix(IncidentWorker_Raid __instance, IncidentParms parms, out SharedBattlefieldNotifications.RaidNotice __state)
    {
        __state = SharedBattlefieldNotifications.raid;
        SharedBattlefieldNotifications.raid = SharedBattlefieldNotifications.Active &&
            __instance.GetType() == typeof(IncidentWorker_RaidEnemy) &&
            SharedBattlefieldNotifications.IsPublicIncident(__instance.def)
                ? new(parms)
                : null;
    }

    static void Finalizer(SharedBattlefieldNotifications.RaidNotice __state) => SharedBattlefieldNotifications.raid = __state;
}

[HarmonyPatch(typeof(PawnRelationUtility), nameof(PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter))]
static class SharedBattlefieldNotificationsRaidText
{
    static void Prefix(TaggedString letterLabel, TaggedString letterText)
    {
        if (SharedBattlefieldNotifications.raid is not { } raid)
            return;
        raid.label = letterLabel;
        raid.text = letterText;
    }
}

// Use the building owner for the letter, leaving explosions and damage in their native context.
[HarmonyPatch]
static class SharedBattlefieldNotificationsShortCircuit
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ShortCircuitUtility), nameof(ShortCircuitUtility.DoShortCircuit));
        yield return AccessTools.Method(typeof(ShortCircuitUtility), nameof(ShortCircuitUtility.TryShortCircuitInRain));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var receive = AccessTools.Method(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
            [typeof(TaggedString), typeof(TaggedString), typeof(LetterDef), typeof(LookTargets), typeof(Faction),
                typeof(Quest), typeof(List<ThingDef>), typeof(string), typeof(int), typeof(bool)]);
        var player = AccessTools.PropertyGetter(typeof(Faction), nameof(Faction.OfPlayer));
        int replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(player))
            {
                // Rain uses OfPlayer to choose between a letter and a message.
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                instruction.operand = AccessTools.Method(typeof(SharedBattlefieldNotificationsShortCircuit), nameof(Receiver));
            }
            if (instruction.Calls(receive))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(SharedBattlefieldNotificationsShortCircuit), nameof(ReceiveLetter));
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1)
            throw new InvalidOperationException($"Expected one short-circuit notification, found {replaced}.");
    }

    internal static Faction Receiver(Thing culprit) =>
        SharedBattlefieldNotifications.Active && culprit.Faction is { IsPlayer: true } owner &&
        owner != Multiplayer.WorldComp.spectatorFaction ? owner : Faction.OfPlayer;

    static void ReceiveLetter(LetterStack stack, TaggedString label, TaggedString text, LetterDef def,
        LookTargets lookTargets, Faction relatedFaction, Quest quest, List<ThingDef> hyperlinkThingDefs,
        string debugInfo, int delayTicks, bool playSound, Thing culprit)
    {
        var previous = SharedBattlefieldNotifications.current;
        SharedBattlefieldNotifications.current = null;
        bool route = SharedBattlefieldNotifications.Active;
        if (route) FactionExtensions.PushFaction(null, Receiver(culprit), force: true);
        try
        {
            stack.ReceiveLetter(label, text, def, lookTargets, relatedFaction, quest,
                hyperlinkThingDefs, debugInfo, delayTicks, playSound);
        }
        finally
        {
            SharedBattlefieldNotifications.current = previous;
            if (route) FactionExtensions.PopFaction();
        }
    }
}

[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), typeof(Letter), typeof(string), typeof(int), typeof(bool))]
static class SharedBattlefieldNotificationsReceive
{
    static void Postfix(LetterStack __instance, Letter let, string debugInfo, int delayTicks, bool playSound) =>
        SharedBattlefieldNotifications.Forward(__instance, let, debugInfo, delayTicks, playSound);
}

// Ordinary fires have a persistent alert, not a vanilla letter. Extend that same
// alert to other settlers' home areas, without changing any faction's fire work.
[HarmonyPatch(typeof(Alert_FireInHomeArea), nameof(Alert_FireInHomeArea.FireInHomeArea), MethodType.Getter)]
static class SharedBattlefieldNotificationsFireAlert
{
    static void Postfix(ref Fire __result)
    {
        if (__result != null || Multiplayer.Client == null || !Multiplayer.GameComp.multifaction ||
            Multiplayer.RealPlayerFaction == null || Multiplayer.RealPlayerFaction == Multiplayer.WorldComp.spectatorFaction)
            return;

        foreach (var map in Find.Maps)
        {
            var fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire);
            if (fires.Count == 0 || !SharedMapFactionArrival.IsFactionMap(Multiplayer.RealPlayerFaction, map))
                continue;

            var participants = SharedBattlefieldNotifications.Participants(map);
            if (participants.Length < 2)
                continue;

            var factionData = map.MpComp().factionData;
            foreach (var thing in fires)
            {
                if (thing.Position.Fogged(map))
                    continue;
                foreach (var faction in participants)
                {
                    if (!factionData[faction.loadID].areaManager.Home[thing.Position])
                        continue;
                    __result = (Fire)thing;
                    return;
                }
            }
        }
    }
}
