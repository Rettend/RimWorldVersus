using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class DefensivePositions
{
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
        // The global transfer buffer assumes only one ship and one owner on the departing map.
        plan.Add(root + "Gravship_Patch", "Insert_BeforeFlightPositionSave", "static Void(Gravship,Building_GravEngine)", nameof(SinglePlayer));
        plan.Add(root + "GravshipPlacementUtility_Patch", "Insert_AfterFlightPositionRestore", "static Void(Gravship,IntVec3,Map)", nameof(SinglePlayer));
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
