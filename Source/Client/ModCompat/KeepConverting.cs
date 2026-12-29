using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.AsyncTime;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Client.ModCompat;

internal sealed class KeepConverting : IExposable
{
    private static Func<KeepConverting> host;
    private static FieldInfo target, ideology;
    private static MethodInfo ability, canUse;
    private int interval = 2500, distance = 50;
    private bool limit = true, wake = true, wait;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "KeepConverting.";
        const string watcher = root + "GameComponent_ConvertWatcher";
        const string settings = root + "KeepConvertingSettings";
        var plan = new ModPatches(assembly, typeof(KeepConverting));
        var comp = assembly.GetType(root + "CompConvertAuto", true);
        target = comp.GetField("convertTarget") ?? throw new MissingFieldException("convertTarget");
        ideology = comp.GetField("convertIdeo") ?? throw new MissingFieldException("convertIdeo");
        ability = plan.Method(root + "KeepConvertingUtils", "GetIdeoAbility", "static Ability(Pawn,AbilityDef)");
        canUse = plan.Method(watcher, "CanUseConvertNow", "static Boolean(Pawn,Pawn)");
        plan.Add(watcher, "CanUseConvertNow", "static Boolean(Pawn,Pawn)", reads: [
            plan.Filter(settings, "limitDistanceToTriggerAutoConvert", 1, nameof(Limit)),
            plan.Filter(settings, "maxDistanceToTriggerAutoConvert", 1, nameof(Distance)),
            plan.Filter(settings, "allowWakingUpTarget", 1, nameof(Wake)),
            plan.Filter(settings, "skipWhenConversionRitualOffPenalty", 1, nameof(Wait))]);
        plan.Add(root + "HarmonyPatches+Patch_Pawn_GetGizmos", "Postfix", "static IEnumerable`1(IEnumerable`1,Pawn)", postfix: nameof(Wire));
        plan.Add(watcher, "GameComponentTick", "Void()", nameof(SinglePlayer));
        plan.Native(typeof(Map), nameof(Map.MapPostTick), postfix: nameof(Tick));
        plan.sync = AccessTools.Method(typeof(KeepConverting), nameof(Set));
        var type = assembly.GetType(settings, true);
        T Read<T>(string name) => (T)type.GetField(name).GetValue(null);
        host = HostSettings.Register("mpKeepConverting", () => new KeepConverting
        {
            interval = Read<int>("ticksBetweenChecks"),
            distance = Read<int>("maxDistanceToTriggerAutoConvert"),
            limit = Read<bool>("limitDistanceToTriggerAutoConvert"),
            wake = Read<bool>("allowWakingUpTarget"),
            wait = Read<bool>("skipWhenConversionRitualOffPenalty")
        }, () => new KeepConverting());
        return plan;
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref interval, "interval", 2500);
        Scribe_Values.Look(ref distance, "distance", 50);
        Scribe_Values.Look(ref limit, "limit", true);
        Scribe_Values.Look(ref wake, "wake", true);
        Scribe_Values.Look(ref wait, "wait");
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Limit(bool local) => SinglePlayer() ? local : host().limit;
    private static int Distance(int local) => SinglePlayer() ? local : host().distance;
    private static bool Wake(bool local) => SinglePlayer() ? local : host().wake;
    private static bool Wait(bool local) => SinglePlayer() ? local : host().wait;

    private static void Wire(Pawn __1, ref IEnumerable<Gizmo> __result)
    {
        if (!SinglePlayer()) __result = Commands(__1, __result);
    }

    private static IEnumerable<Gizmo> Commands(Pawn guide, IEnumerable<Gizmo> original)
    {
        var mod = target.DeclaringType.Assembly;
        foreach (var gizmo in original)
        {
            if (gizmo is Command_Target pick && pick.action?.Method.Module.Assembly == mod)
            {
                if (guide.Faction != Multiplayer.RealPlayerFaction) continue;
                var valid = pick.targetingParams.validator;
                pick.targetingParams.validator = info => info.Thing is Pawn pawn && Eligible(guide, pawn) && valid(info);
                pick.action = info => { if (info.Pawn != null) Set(guide, info.Pawn, false); };
            }
            if (gizmo is Command_Action cancel && cancel.action?.Method.Module.Assembly == mod)
            {
                if (guide.Faction != Multiplayer.RealPlayerFaction) continue;
                cancel.action = () => Set(guide, null, true);
            }
            yield return gizmo;
        }
    }

    private static ThingComp Comp(Pawn pawn) => pawn.AllComps.FirstOrDefault(c => c.GetType() == target.DeclaringType);
    private static Ability ConvertAbility(Pawn guide) =>
        (Ability)ability.Invoke(null, [guide, DefDatabase<AbilityDef>.GetNamed("Convert")]);

    private static bool Eligible(Pawn guide, Pawn pawn) =>
        pawn is { Spawned: true, Dead: false } && pawn.Map == guide.Map && pawn != guide &&
        (pawn.IsPrisoner ? pawn.HostFaction : pawn.Faction) == guide.Faction && pawn.Ideo != guide.Ideo &&
        pawn.RaceProps.Humanlike && (pawn.IsPrisoner || !pawn.HostileTo(guide));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Set(Pawn guide, Pawn pawn, bool cancel)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || guide is not { Spawned: true, Dead: false } ||
            guide.Faction != actor || guide.IsPrisoner || Comp(guide) is not { } comp) return;
        using var scope = new FactionMapScope(guide.Map, actor);
        if (!cancel && (!guide.IsColonistPlayerControlled || !Eligible(guide, pawn) ||
            ConvertAbility(guide)?.CompOfType<CompAbilityEffect_Convert>()?.Valid(new LocalTargetInfo(pawn)) != true)) return;
        target.SetValue(comp, cancel ? null : pawn);
        ideology.SetValue(comp, guide.Ideo);
        if (!cancel) Check(guide, pawn, comp);
    }

    // The mod's world watcher runs outside the map clock and the guide's colony context.
    private static void Tick(Map __instance)
    {
        if (SinglePlayer() || AsyncTimeComp.tickingMap != __instance ||
            Find.TickManager.TicksGame % Math.Max(1, host().interval) != 0) return;
        foreach (var guide in __instance.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Humanlike)
                     .OrderBy(p => p.thingIDNumber))
        {
            if (Comp(guide) is not { } comp || target.GetValue(comp) is not Pawn pawn) continue;
            if (!PlayerRelations.Player(guide.Faction) || guide.IsPrisoner)
            {
                target.SetValue(comp, null);
                continue;
            }
            using var scope = new FactionMapScope(__instance, guide.Faction);
            Check(guide, pawn, comp);
        }
    }

    private static void Check(Pawn guide, Pawn pawn, ThingComp comp)
    {
        if (!guide.IsColonistPlayerControlled || guide.Ideo == null || guide.Ideo != ideology.GetValue(comp) ||
            !Eligible(guide, pawn) || ConvertAbility(guide) is not { } convert)
        {
            target.SetValue(comp, null);
            return;
        }
        if ((bool)canUse.Invoke(null, [guide, pawn]) && convert.CanApplyOn(new LocalTargetInfo(pawn)))
        {
            var queue = KeyIsDownPatch.shouldQueue;
            KeyIsDownPatch.shouldQueue = false;
            try { guide.jobs.TryTakeOrderedJob(convert.GetJob(pawn, LocalTargetInfo.Invalid), JobTag.Misc); }
            finally { KeyIsDownPatch.shouldQueue = queue; }
        }
    }
}
