using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Multiplayer.Client.ModCompat;

internal static class CaravanFormation
{
    private sealed class Spots
    {
        public IntVec3 exit = IntVec3.Invalid;
        public IntVec3 meeting = IntVec3.Invalid;
    }

    private static readonly ConditionalWeakTable<CaravanFormingSession, Spots> spots = new();
    private static FieldInfo exit, meeting;
    private static MethodInfo moveExit, moveMeeting, enter;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "CaravanFormationImprovements.";
        const string leave = root + "Utility_ChooseMapCellWhereToLeave";
        const string form = root + "ChangeFormationCell";
        const string arrive = root + "Utility_ChooseMapCellWhereToEnter";
        var plan = new ModPatches(assembly, typeof(CaravanFormation));
        FieldInfo Field(Type type, string name) => type.GetField(name) ?? throw new MissingFieldException(type.FullName, name);
        var mod = LoadedModManager.GetMod(assembly.GetType(root + "Settings_CFI", true));
        var settings = Field(mod.GetType(), "settings").GetValue(mod);
        var options = settings.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)
            .OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => f.Name + "=" + f.GetValue(settings)).ToArray();
        MultiplayerData.localDefInfos["CaravanFormationImprovements"] = MultiplayerData.GetDefInfo(options, GenText.StableStringHash);
        exit = Field(assembly.GetType(leave, true), "cellToLeave");
        meeting = Field(assembly.GetType(form, true), "cellToForm");
        plan.Add(form, "SelectFormationCell", "static Void(Map,Lord,Boolean,Boolean,Boolean,Boolean,Dialog_FormCaravan)", nameof(Form));
        plan.Add(leave, "SelectExitCell", "static Void(Map,List`1,Boolean,Boolean,Boolean,Boolean,Dialog_FormCaravan)", nameof(Leave));
        plan.Add(arrive, "SelectEntryCell", "static Void(Map,Caravan,PlanetTile,Func`1)", nameof(Arrive));
        MethodInfo Callback(string type, string name, params string[] fields)
        {
            var method = plan.Method(type, name, "Void(LocalTargetInfo)");
            foreach (string field in fields) Field(method.DeclaringType, field);
            return method;
        }
        moveMeeting = Callback(form + "+<>c__DisplayClass4_0", "<SelectFormationCell>b__1", "changeField", "lord");
        moveExit = Callback(leave + "+<>c__DisplayClass4_0", "<SelectExitCell>b__1", "changeField", "pawns");
        enter = Callback(arrive + "+<>c__DisplayClass0_0", "<SelectEntryCell>b__0", "map", "caravan", "pathDestination", "arrivalActionGetter");
        plan.Add(root + "PauseAndUnpause", "PauseCaravan", "static Void(Pawn)", nameof(Pause));
        plan.Add(root + "PauseAndUnpause", "UnpauseCaravan", "static Void(Pawn)", nameof(Resume));
        plan.Add(root + "LeaveEarly", "TellCaravanToLeaveEarly", "static Void(Pawn)", nameof(Early));
        plan.Native(typeof(CaravanFormingSession), nameof(CaravanFormingSession.ExposeData), postfix: nameof(Expose));
        plan.Native(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.TryFormAndSendCaravan), nameof(Begin), finalizer: nameof(End));
        void Filter(string type, string name, string signature, string prefix = null) =>
            plan.Add(root + type, name, signature, prefix, change: il =>
                ModPatches.Replace(il, OpCodes.Callvirt, "Verse.ListerBuildings.AllBuildingsColonistOfDef", 1,
                    AccessTools.Method(typeof(CaravanFormation), nameof(Owned))));
        Filter("GetEnterCell_Prefix", "Prefix", "static Boolean(Caravan,Map,IntVec3&)", nameof(Arrival));
        Filter("TryFindExitSpot_Prefix", "Prefix", "static Boolean(IntVec3&,Boolean&,List`1,Map)");
        Filter("TryFormAndSendCaravan_Transpiler", "ExitSpotAvailable", "static Boolean(Map)");
        Filter("PlaceWorker_MapEdge", "PostPlace", "Void(Map,BuildableDef,IntVec3,Rot4)");
        plan.Add(root + "Enter_Patch", "Postfix", "static Void(List`1,Map)", nameof(Rope), change: il =>
            ModPatches.Replace(il, OpCodes.Ldfld, "Verse.ListerBuildings.allBuildingsHitchingPosts", 1,
                AccessTools.Method(typeof(CaravanFormation), nameof(Posts))));
        return plan;
    }

    private static bool Arrival(Caravan __0, ref bool __result)
    {
        if (Multiplayer.Client == null || !Multiplayer.InInterface && __0?.Faction == Faction.OfPlayer) return true;
        __result = true;
        return false;
    }

    private static bool Rope(List<Pawn> __0) => Multiplayer.Client == null ||
        __0 is { Count: > 0 } && __0.All(p => SendablePawns.Allowed(p, Faction.OfPlayer));

    private static List<Building> Owned(ListerBuildings buildings, ThingDef def)
    {
        var list = buildings.AllBuildingsColonistOfDef(def);
        return Multiplayer.Client == null ? list : list.FindAll(b => b.Faction == Faction.OfPlayer);
    }

    private static HashSet<Building> Posts(ListerBuildings buildings) => Multiplayer.Client == null
        ? buildings.allBuildingsHitchingPosts
        : buildings.allBuildingsHitchingPosts.Where(b => b.Faction == Faction.OfPlayer).OrderBy(b => b.thingIDNumber).ToHashSet();

    private static void Expose(CaravanFormingSession __instance)
    {
        var value = spots.GetOrCreateValue(__instance);
        Scribe_Values.Look(ref value.exit, "versusExit", IntVec3.Invalid);
        Scribe_Values.Look(ref value.meeting, "versusMeeting", IntVec3.Invalid);
    }

    private static void Begin(Dialog_FormCaravan __instance, ref bool __state)
    {
        if (Multiplayer.Client == null || !Multiplayer.ExecutingCmds || __instance is not CaravanFormingProxy proxy) return;
        var session = proxy.map.MpComp().sessionManager.GetFirstWithId<CaravanFormingSession>(proxy.originalSessionId);
        if (session == null || session.faction != TickPatch.currentExecutingCmdFaction) return;
        var value = spots.GetOrCreateValue(session);
        __state = true;
        exit.SetValue(null, Valid(value.exit, session.map, true) ? value.exit : IntVec3.Invalid);
        meeting.SetValue(null, Valid(value.meeting, session.map, false) ? value.meeting : IntVec3.Invalid);
    }

    private static void End(bool __state)
    {
        if (!__state) return;
        exit.SetValue(null, IntVec3.Invalid);
        meeting.SetValue(null, IntVec3.Invalid);
    }

    private static bool Valid(IntVec3 cell, Map map, bool edge) =>
        map != null && cell.InBounds(map) && cell.Standable(map) && !cell.Fogged(map) && (!edge || cell.DistanceToEdge(map) <= 1);

    private static bool Form(Map __0, Lord __1, Dialog_FormCaravan __6) => Choose(__0, __1, __6, false);
    private static bool Leave(Map __0, List<Pawn> __1, Dialog_FormCaravan __6) =>
        Choose(__0, __6 == null ? __1?.FirstOrDefault()?.GetLord() : null, __6, true);

    private static bool Choose(Map map, Lord lord, Dialog_FormCaravan dialog, bool edge)
    {
        if (Multiplayer.Client == null) return true;
        if (!Multiplayer.ShouldSync) return false;
        var proxy = dialog as CaravanFormingProxy;
        var session = proxy?.Session;
        if (session == null && (!Controls(lord, Multiplayer.RealPlayerFaction) ||
            lord.CurLordToil is LordToil_PrepareCaravan_Pause)) return false;
        if (session != null && !SyncFieldUtil.FlushSession(session)) return false;
        proxy?.Close();
        Pick(map, edge, cell =>
        {
            if (session != null) SetSpot(session, cell, edge);
            else Move(lord, cell, edge);
        }, () =>
        {
            if (proxy?.Session != null && !Find.WindowStack.IsOpen(proxy)) Find.WindowStack.Add(proxy);
        });
        return false;
    }

    private static void Pick(Map map, bool edge, Action<IntVec3> apply, Action finish)
    {
        CameraJumper.TryJump(map.Center, map);
        var cells = edge ? CellRect.WholeMap(map).EdgeCells.Where(c => Valid(c, map, true)).ToList() : null;
        var parameters = new TargetingParameters { canTargetLocations = true, validator = t => Valid(t.Cell, map, edge) };
        Find.Targeter.BeginTargeting(parameters, t =>
        {
            if (Multiplayer.ShouldSync && Find.CurrentMap == map && Valid(t.Cell, map, edge)) apply(t.Cell);
        }, t =>
        {
            if (edge) GenDraw.DrawFieldEdges(cells, Color.green);
            GenDraw.DrawTargetHighlight(t.Cell);
        }, _ => true, actionWhenFinished: finish);
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void SetSpot(CaravanFormingSession session, IntVec3 cell, bool edge)
    {
        if (exit == null || session.faction != TickPatch.currentExecutingCmdFaction ||
            !PlayerRelations.Player(session.faction) || !Valid(cell, session.map, edge)) return;
        var value = spots.GetOrCreateValue(session);
        if (edge) value.exit = cell;
        else value.meeting = cell;
    }

    private static bool Controls(Lord lord, Faction actor) => PlayerRelations.Player(actor) && lord?.faction == actor &&
        lord.LordJob is LordJob_FormAndSendCaravan && lord.ownedPawns.Count > 0 &&
        lord.ownedPawns.All(p => SendablePawns.Allowed(p, actor));

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Move(Lord lord, IntVec3 cell, bool edge)
    {
        if (exit == null || !Controls(lord, TickPatch.currentExecutingCmdFaction) || !Valid(cell, lord.Map, edge) ||
            lord.CurLordToil is LordToil_PrepareCaravan_Pause ||
            !edge && lord.CurLordToil is LordToil_PrepareCaravan_Leave ||
            lord.ownedPawns.Any(p => p.IsColonist && !p.Downed && !p.CanReach(cell, PathEndMode.Touch, Danger.Deadly))) return;
        try
        {
            if (edge) Invoke(moveExit, cell, ("changeField", true), ("pawns", lord.ownedPawns));
            else Invoke(moveMeeting, cell, ("changeField", true), ("lord", lord));
        }
        finally { End(true); }
    }

    private static bool Arrive(Map __0, Caravan __1)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync && __0 != null && __1?.Faction == Multiplayer.RealPlayerFaction)
            Pick(__0, true, cell => Enter(__1, __0, cell), () => CameraJumper.TryJump(__1));
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Enter(Caravan caravan, Map map, IntVec3 cell)
    {
        if (enter == null || caravan.Faction != TickPatch.currentExecutingCmdFaction || !PlayerRelations.Player(caravan.Faction) ||
            !caravan.Spawned || !Valid(cell, map, true) || !CaravanArrivalAction_Enter.CanEnter(caravan, map.Parent).Accepted) return;
        Func<CaravanArrivalAction> arrival = () => new CaravanArrivalAction_Enter(map.Parent);
        Invoke(enter, cell, ("caravan", caravan), ("map", map), ("pathDestination", map.Tile), ("arrivalActionGetter", arrival));
    }

    private static void Invoke(MethodInfo method, IntVec3 cell, params (string name, object value)[] fields)
    {
        var callback = Activator.CreateInstance(method.DeclaringType, true);
        foreach (var (name, value) in fields) method.DeclaringType.GetField(name).SetValue(callback, value);
        method.Invoke(callback, [new LocalTargetInfo(cell)]);
    }

    private static bool Pause(Pawn __0) => Send(__0, 0);
    private static bool Resume(Pawn __0) => Send(__0, 1);
    private static bool Early(Pawn __0) => Send(__0, 2);

    private static bool Send(Pawn pawn, int action)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync && pawn?.GetLord() is { } lord) Memo(lord, action);
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Memo(Lord lord, int action)
    {
        if (exit == null || !Controls(lord, TickPatch.currentExecutingCmdFaction)) return;
        lord.ReceiveMemo(action switch { 0 => "CFI_Pause", 1 => "CFI_Unpause", _ => "CFI_LeaveEarly" });
    }
}
