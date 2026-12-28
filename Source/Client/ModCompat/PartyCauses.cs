using System.Collections;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld.Planet;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class PartyCauses
{
    [ThreadStatic] private static SkillDef skill;
    [ThreadStatic] private static Faction receiver;
    private static PropertyInfo first, second, origin, day, definition;
    private static FieldInfo causes, lastDay, lifetime;
    private static readonly ConditionalWeakTable<object, History> history = new();

    private sealed class History
    {
        internal List<Event> events = new();
    }

    private sealed class Event : IExposable
    {
        public int owner, map, date;
        public string cause, otherDef, otherType;
        public Thing subject, other;

        public void ExposeData()
        {
            Scribe_Values.Look(ref owner, "owner");
            Scribe_Values.Look(ref map, "map");
            Scribe_Values.Look(ref date, "day");
            Scribe_Values.Look(ref cause, "cause");
            Scribe_Values.Look(ref otherDef, "otherDef");
            Scribe_Values.Look(ref otherType, "otherType");
            Scribe_References.Look(ref subject, "subject");
            Scribe_References.Look(ref other, "other");
        }

        public object Make(Map location)
        {
            var def = GenDefDatabase.GetDefSilentFail(definition.PropertyType, cause);
            if (def == null) return null;
            var result = Activator.CreateInstance(first.DeclaringType, date, def);
            origin.SetValue(result, location);
            first.SetValue(result, subject);
            object target = otherType != null && GenTypes.GetTypeInAnyAssembly(otherType) is { } type
                ? GenDefDatabase.GetDefSilentFail(type, otherDef) : other;
            second.SetValue(result, target is SkillDef learned ? learned.label : target);
            return result;
        }
    }

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string tracker = "MeaningfulParties.PartyCauses.PartyCauseTracker";
        var plan = new ModPatches(assembly, typeof(PartyCauses));
        var type = assembly.GetType("MeaningfulParties.PartyCauses.PartyCause", true);
        PropertyInfo Property(string name) => type.GetProperty(name) ?? throw new MissingMemberException(name);
        first = Property("Target");
        second = Property("Target2");
        day = Property("Day");
        definition = Property("Def");
        origin = Property("OriginMap");
        lifetime = AccessTools.Field(definition.PropertyType, "daysLength");
        causes = AccessTools.Field(assembly.GetType(tracker, true), "_partyCauses");
        lastDay = AccessTools.Field(causes.DeclaringType, "_lastDay");
        if (lifetime == null || lastDay == null) throw new MissingFieldException(tracker);
        void Random(List<CodeInstruction> il) => ModPatches.Replace(il, OpCodes.Callvirt, "System.Random.Next", 1,
            AccessTools.Method(typeof(PartyCauses), nameof(Roll)));
        void CheckColonist(List<CodeInstruction> il, OpCode opcode) =>
            ModPatches.Replace(il, opcode, "Verse.Pawn.get_IsColonist", 1, AccessTools.Method(typeof(PartyCauses), nameof(Colonist)));
        plan.Add("MeaningfulParties.Patches.TaleRecorder_RecordTale", "Prefix", "static Void(TaleDef,Object[])",
            nameof(Tale), finalizer: nameof(EndTale), change: il => CheckColonist(il, OpCodes.Callvirt));
        plan.Add("MeaningfulParties.Patches.Pawn_HealthTracker_RemoveHediff", "Postfix", "static Void(Hediff)",
            change: il => CheckColonist(il, OpCodes.Callvirt));
        plan.Add("MeaningfulParties.Patches.CompDevourer_DigestJobFinished", "Prefix", "static Void(CompDevourer,Int32,Int32)",
            change: il => CheckColonist(il, OpCodes.Call));
        plan.Add("MeaningfulParties.Patches.IncidentWorker_TryExecute", "Postfix",
            "static Void(IncidentWorker,IncidentParms,Boolean&)", nameof(Incident), finalizer: nameof(EndIncident));
        plan.Add(tracker, "WorldComponentTick", "Void()", change: Random);
        plan.Add(tracker, "ColonistsAndBondedAnimals", "static IEnumerable`1()", nameof(Colonists));
        plan.Add(tracker, "PushPartyCause", "Void(PartyCause)", nameof(Record));
        plan.Add(tracker, "PullPartyCause", "PartyCause(Map)", nameof(Begin), nameof(Consume), nameof(End), Random);
        plan.Add("MeaningfulParties.Patches.GatheringWorker_SendLetter", "Prefix",
            "static Boolean(GatheringWorker,IntVec3,Pawn)", nameof(Host), finalizer: nameof(Restore));
        plan.Native(typeof(WorldComponent), nameof(WorldComponent.ExposeData), postfix: nameof(Expose));
        return plan;
    }

    private static bool Colonist(Pawn pawn) => Multiplayer.Client == null ? pawn.IsColonist :
        Patches.RecacheColonistBelieverCountPatch.IsColonistAnyFaction(pawn);

    private static void Tale(TaleDef __0, object[] __1, out SkillDef __state)
    {
        __state = skill;
        skill = Multiplayer.Client != null && __0.defName == "GainedMasterSkillWithPassion" ?
            __1?.ElementAtOrDefault(1) as SkillDef : null;
    }

    private static void EndTale(SkillDef __state) => skill = __state;

    private static bool Incident(IncidentWorker __0, IncidentParms __1, out Faction __state)
    {
        __state = receiver;
        receiver = null;
        if (Multiplayer.Client == null || __0.def.defName is not
            ("RaidEnemy" or "GameEndedWanderersJoin" or "GiveQuest_EndGame_ShipEscape" or "Infestation" or "ManhunterPack"))
            return true;
        receiver = SharedMapIncidentContext.ReceivingFaction(__1?.target as Map) ?? Faction.OfPlayerSilentFail;
        return PlayerRelations.Participating(receiver);
    }

    private static void EndIncident(Faction __state) => receiver = __state;

    private static int Roll(System.Random random, int max) => Multiplayer.Client == null ? random.Next(max) : Rand.Range(0, max);

    private static bool Colonists(ref IEnumerable<Pawn> __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = Find.Maps.SelectMany(m => m.mapPawns.AllPawnsSpawned)
            .Where(p => PlayerRelations.Player(p.Faction) && (Patches.RecacheColonistBelieverCountPatch.IsColonistAnyFaction(p) ||
                p.IsAnimal && p.relations?.DirectRelations.Any(r => r.def == PawnRelationDefOf.Bond) == true))
            .OrderBy(p => p.thingIDNumber);
        return false;
    }

    private static bool Host(Pawn __2, out Map __state, ref bool __result)
    {
        __state = null;
        if (Multiplayer.Client == null) return true;
        if (!PlayerRelations.Player(__2?.Faction) || __2.Map == null)
        {
            __result = true;
            return false;
        }
        __state = __2.Map;
        __state.PushFaction(__2.Faction, force: true);
        return true;
    }

    private static void Restore(Map __state) => __state?.PopFaction();

    private static bool Record(object __instance, object __0)
    {
        var def = (Def)definition.GetValue(__0);
        if (Multiplayer.Client == null || (int)lifetime.GetValue(def) <= 0) return true;
        if (Multiplayer.InInterface) return false;
        var subject = first.GetValue(__0) as Thing;
        var other = skill ?? second.GetValue(__0);
        if (other is LocalTargetInfo target) other = target.Thing;
        var owner = (subject as Pawn)?.HostFaction ?? subject?.Faction ?? (other as Thing)?.Faction ?? receiver;
        var map = (origin.GetValue(__0) as Map)?.uniqueID ?? -1;
        var events = history.GetOrCreateValue(__instance).events;
        events.RemoveAll(Expired);
        foreach (var faction in Find.FactionManager.AllFactions.Where(PlayerRelations.Participating).OrderBy(f => f.loadID))
        {
            if (owner != null && faction != owner) continue;
            if (events.Any(e => e.owner == faction.loadID && e.map == map && e.subject == subject &&
                e.cause == def.defName && e.other == other as Thing && e.otherDef == (other as Def)?.defName)) continue;
            events.Add(new Event { owner = faction.loadID, map = map, date = (int)day.GetValue(__0), cause = def.defName,
                subject = subject, other = other as Thing, otherDef = (other as Def)?.defName,
                otherType = (other as Def)?.GetType().FullName });
        }
        return false;
    }

    private static void Begin(object __instance, Map __0, out Dictionary<object, Event> __state)
    {
        __state = null;
        if (Multiplayer.Client == null) return;
        var events = history.GetOrCreateValue(__instance).events;
        events.RemoveAll(Expired);
        __state = new();
        foreach (var e in events)
        {
            if (e.owner != Faction.OfPlayer.loadID || e.map != -1 && e.map != __0.uniqueID) continue;
            if (e.Make(__0) is not { } entry) continue;
            __state.Add(entry, e);
            ((IList)causes.GetValue(__instance)).Add(entry);
        }
    }

    private static bool Expired(Event e) => GenDefDatabase.GetDefSilentFail(definition.PropertyType, e.cause) is not { } def ||
        GenDate.DaysPassed - e.date > (int)lifetime.GetValue(def);

    private static void Consume(object __instance, object __result, Dictionary<object, Event> __state)
    {
        if (__result != null && __state != null && __state.TryGetValue(__result, out var selected))
            history.GetOrCreateValue(__instance).events.Remove(selected);
    }

    private static void End(object __instance, Dictionary<object, Event> __state)
    {
        if (__state == null) return;
        var list = (IList)causes.GetValue(__instance);
        foreach (var entry in __state.Keys) list.Remove(entry);
    }

    private static void Expose(WorldComponent __instance)
    {
        if (Multiplayer.Client == null || __instance.GetType() != causes.DeclaringType) return;
        int date = (int)lastDay.GetValue(__instance);
        Scribe_Values.Look(ref date, "versusPartyDay");
        lastDay.SetValue(__instance, date);
        var data = history.GetOrCreateValue(__instance);
        Scribe_Collections.Look(ref data.events, "versusPartyCauses", LookMode.Deep);
        data.events ??= new();
    }
}
