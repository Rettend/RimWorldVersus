using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class DefensivePositions
{
    private static bool advanced;
    private static readonly ConditionalWeakTable<Gravship, Flight> flights = new();
    private sealed class Flight { internal List<Entry> entries = new(); }

    private sealed class Entry : IExposable
    {
        internal int id, owner;
        internal List<IntVec3> slots = new();
        internal List<int> keys = new();

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "thing");
            Scribe_Values.Look(ref owner, "owner");
            Scribe_Collections.Look(ref slots, "slots", LookMode.Value);
            Scribe_Collections.Look(ref keys, "keys", LookMode.Value);
        }
    }

    private static MethodInfo handler, setPosition, attach;
    private static FieldInfo positions, handlers, squads, members, number;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "DefensivePositions.";
        var plan = new ModPatches(assembly, typeof(DefensivePositions));
        const string map = root + "DefensivePositionsMapComponent";
        const string squad = root + "PawnSquadHandler";
        const string saved = root + "PawnSavedPositions";
        FieldInfo Field(string type, string name) => AccessTools.Field(assembly.GetType(type, true), name)
            ?? throw new MissingFieldException(type, name);
        positions = Field(saved, "savedPositions");
        handlers = Field(map, "handlers");
        squads = Field(map, "pawnSquads");
        members = Field(root + "PawnSquad", "members");
        number = Field(root + "PawnSquad", "squadId");
        handler = plan.Method(map, "GetOrAddPawnHandler", "PawnSavedPositionHandler(Pawn)");
        attach = plan.Method(saved, "AssignOwner", "Void(Pawn)");
        setPosition = plan.Method(saved, "SetPosition", "Void(Int32,IntVec3)");
        plan.Add(map, "GetOrAddPawnHandler", "PawnSavedPositionHandler(Pawn)", nameof(Read));
        plan.Add(saved, "SetPosition", "Void(Int32,IntVec3)", nameof(Position));
        plan.Add(saved, "get_ShouldBeSaved", "Boolean()", nameof(Keep));
        plan.Add(squad, "ReassignSquadMembers", "Void(Int32,List`1)", nameof(Assign));
        plan.Add(squad, "ClearSquad", "Void(Int32)", nameof(Clear));
        plan.Add(squad, "TryFindSquad", "PawnSquad(Int32)", nameof(Lookup));
        plan.Native(typeof(Gravship), nameof(Gravship.ExposeData), postfix: nameof(Expose));
        plan.Add(map, "ScheduleAdvancedModeToggle", "Void()", nameof(Toggle));
        plan.Add(root + "DefensivePositionsWorldComponent", "get_AdvancedModeEnabled", "Boolean()", nameof(Advanced));
        plan.Add(root + "DefensivePositionsWorldComponent", "set_AdvancedModeEnabled", "Void(Boolean)", nameof(Preference));
        plan.Add(root + "Gravship_Patch", "Insert_BeforeFlightPositionSave", "static Void(Gravship,Building_GravEngine)", nameof(Launch));
        plan.Add(root + "GravshipPlacementUtility_Patch", "Insert_AfterFlightPositionRestore", "static Void(Gravship,IntVec3,Map)", nameof(Land));
        plan.Add(root + "DefensivePositionsWorldComponent", "ExposeData", "Void()", nameof(SinglePlayer));
        plan.sync = AccessTools.Method(typeof(DefensivePositions), nameof(Change));
        plan.Add(root + "JobDriver_DraftToPosition", "TryFindMannableGunAtPosition",
            "static CompMannable(Pawn,IntVec3)", postfix: nameof(OwnGun));
        plan.Add(root + "DraftController_GetGizmos_Patch", "InsertDefensivePositionGizmo",
            "static Void(Pawn_DraftController,IEnumerable`1&)", nameof(Owned));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Owned(Pawn_DraftController __0) => SinglePlayer() || __0.pawn.Faction == Multiplayer.RealPlayerFaction;

    private static bool Toggle() => Preference(!advanced);

    private static bool Preference(bool __0)
    {
        if (SinglePlayer()) return true;
        advanced = __0;
        return false;
    }

    private static bool Advanced(ref bool __result)
    {
        if (SinglePlayer()) return true;
        __result = advanced;
        return false;
    }

    private static void Expose(Gravship __instance)
    {
        if (SinglePlayer()) return;
        var flight = flights.GetOrCreateValue(__instance);
        Scribe_Collections.Look(ref flight.entries, "mpDefensivePositions", LookMode.Deep);
        flight.entries ??= new();
    }

    private static bool Launch(Gravship __0, Building_GravEngine __1)
    {
        if (SinglePlayer()) return true;
        var component = __1.Map.GetComponent(handler.DeclaringType);
        var saved = (IDictionary)handlers.GetValue(component);
        var groups = (IList)squads.GetValue(component);
        var flight = flights.GetOrCreateValue(__0);
        var floor = __1.ValidSubstructure;
        foreach (var thing in __0.Things.Concat(__0.Pawns).Where(t => PlayerRelations.Player(t.Faction))
                     .OrderBy(t => t.thingIDNumber))
        {
            var entry = new Entry { id = thing.thingIDNumber, owner = thing.Faction.loadID };
            if (thing is Pawn pawn && saved[pawn] is { } data)
            {
                entry.slots = ((List<IntVec3>)positions.GetValue(data))
                    .Select(c => floor.Contains(c) ? c - __0.originalPosition : IntVec3.Invalid).ToList();
                saved.Remove(pawn);
            }
            foreach (var group in groups)
            {
                int key = (int)number.GetValue(group);
                if (key / 10 == entry.owner && ((List<Thing>)members.GetValue(group)).Remove(thing))
                    entry.keys.Add(key);
            }
            if (entry.keys.Count > 0 || entry.slots.Any(c => c.IsValid)) flight.entries.Add(entry);
        }
        return false;
    }

    private static bool Land(Gravship __0, IntVec3 __1, Map __2)
    {
        if (SinglePlayer()) return true;
        if (!flights.TryGetValue(__0, out var flight)) return false;
        var component = __2.GetComponent(handler.DeclaringType);
        var groups = (IList)squads.GetValue(component);
        var aboard = __0.Things.Concat(__0.Pawns).ToDictionary(t => t.thingIDNumber);
        foreach (var entry in flight.entries)
        {
            if (!aboard.TryGetValue(entry.id, out var thing) || thing.Map != __2 ||
                thing.Faction?.loadID != entry.owner || thing is Pawn { IsPrisoner: true }) continue;
            if (thing is Pawn pawn && entry.slots.Count > 0)
            {
                var data = handler.Invoke(component, [pawn]);
                foreach (var (cell, slot) in entry.slots.Select((c, i) => (c, i)))
                {
                    if (!cell.IsValid) continue;
                    var dest = __1 + PrefabUtility.GetAdjustedLocalPosition(cell, __0.Rotation);
                    if (dest.InBounds(__2)) setPosition.Invoke(data, [slot, dest]);
                }
            }
            foreach (int key in entry.keys)
            {
                var squad = groups.Cast<object>().FirstOrDefault(s => (int)number.GetValue(s) == key);
                if (squad == null)
                {
                    squad = Activator.CreateInstance(number.DeclaringType);
                    number.SetValue(squad, key);
                    groups.Add(squad);
                }
                var list = (List<Thing>)members.GetValue(squad);
                if (!list.Contains(thing)) list.Add(thing);
            }
        }
        flights.Remove(__0);
        return false;
    }

    private static bool Keep(Pawn ___owner, object __instance, ref bool __result)
    {
        if (SinglePlayer()) return true;
        __result = ___owner is { Destroyed: false } && PlayerRelations.Player(___owner.Faction) &&
            ((List<IntVec3>)positions.GetValue(__instance)).Any(c => c.IsValid);
        return false;
    }

    private static bool Read(object __instance, Pawn __0, ref object __result)
    {
        if (!Multiplayer.InInterface) return true;
        __result = ((IDictionary)handlers.GetValue(__instance))[__0];
        if (__result == null)
        {
            __result = Activator.CreateInstance(handler.ReturnType);
            attach.Invoke(__result, [__0]);
        }
        return false;
    }

    private static bool Position(Pawn ___owner, int __0, IntVec3 __1)
    {
        if (!Multiplayer.InInterface) return true;
        Change(___owner.Map, __0, __1, [___owner]);
        return false;
    }

    private static bool Lookup(ref int __0)
    {
        if (SinglePlayer()) return true;
        if (!PlayerRelations.Player(Multiplayer.RealPlayerFaction)) return false;
        __0 += Multiplayer.RealPlayerFaction.loadID * 10;
        return true;
    }

    private static bool Assign(MapComponent ___mapComponent, int __0, List<Thing> __1)
    {
        if (SinglePlayer()) return true;
        Change(___mapComponent.map, __0 + 4, IntVec3.Invalid, __1.ToArray());
        return false;
    }

    private static bool Clear(MapComponent ___mapComponent, int __0)
    {
        if (SinglePlayer()) return true;
        Change(___mapComponent.map, __0 + 4, IntVec3.Invalid, []);
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Change(Map map, int slot, IntVec3 cell, Thing[] selected)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (map == null || !PlayerRelations.Player(actor) || selected == null ||
            selected.Any(t => t is not (Pawn or Building) || t.Destroyed || t.Faction != actor || t is Pawn { IsPrisoner: true })) return;
        var component = map.GetComponent(handler.DeclaringType);
        if (slot is >= 0 and < 4)
        {
            if (selected.Length != 1 || selected[0] is not Pawn pawn || pawn.Map != map || !pawn.IsPlayerControlled ||
                cell != IntVec3.Invalid && !cell.InBounds(map)) return;
            setPosition.Invoke(handler.Invoke(component, [pawn]), [slot, cell]);
        }
        else if (slot is >= 5 and <= 13)
        {
            var list = (IList)squads.GetValue(component);
            int key = actor.loadID * 10 + slot - 4;
            var old = list.Cast<object>().FirstOrDefault(s => (int)number.GetValue(s) == key);
            if (old != null) list.Remove(old);
            if (selected.Length == 0) return;
            var entry = Activator.CreateInstance(number.DeclaringType);
            number.SetValue(entry, key);
            members.SetValue(entry, selected.Distinct().ToList());
            list.Add(entry);
        }
    }

    private static void OwnGun(Pawn __0, ref CompMannable __result)
    {
        if (!SinglePlayer() && __result?.parent.Faction != __0.Faction) __result = null;
    }
}
