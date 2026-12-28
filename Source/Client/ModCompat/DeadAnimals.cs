using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class DeadAnimals
{
    private static readonly ConditionalWeakTable<Corpse, List<int>> checkedBy = new();
    private static Func<ModSettings> options;
    private static FieldInfo settings, allow, notify, pause, area;
    private static MethodInfo evaluate;

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(DeadAnimals));
        const string component = "AllowDeadAnimals.AllowDeadAnimalsMapComponent";
        plan.Add(component, "FinalizeInit", "Void()", prefix: nameof(SinglePlayer));
        plan.Add(component, "MapComponentTick", "Void()", prefix: nameof(Check));
        plan.Add(component, "ExposeData", "Void()", prefix: nameof(SinglePlayer));
        plan.Native(typeof(Corpse), nameof(Corpse.ExposeData), postfix: nameof(Expose));
        var type = assembly.GetType("AllowDeadAnimals.AllowDeadAnimalsModSettings", true);
        FieldInfo Field(string name, Type expected) => type.GetField(name) is { IsStatic: false } field && field.FieldType == expected
            ? field : throw new MissingFieldException(type.FullName, name);
        allow = Field("allow", typeof(bool));
        notify = Field("notify", typeof(bool));
        pause = Field("pauseDuringCombat", typeof(bool));
        area = Field("restrictedAreaName", typeof(string));
        settings = AccessTools.Field(assembly.GetType(component, true), "_settings");
        if (settings?.FieldType != type) throw new MissingFieldException(component, "_settings");
        evaluate = plan.Method(component, "EvaluateCorpseLazy", "Boolean(Corpse,Faction,Int32)");
        plan.Add(component, "IsInAllowedZone", "Boolean(IntVec3)", change: il =>
            ModPatches.Replace(il, OpCodes.Call, "Verse.AreaManager.GetLabeled", 1,
                AccessTools.Method(typeof(DeadAnimals), nameof(NamedArea))));
        options = HostSettings.Register("mpDeadAnimals", type);
        return plan;
    }

    private static Area NamedArea(AreaManager areas, string name) => SinglePlayer() ? areas.GetLabeled(name) :
        areas.AllAreas.OfType<Area_Allowed>().FirstOrDefault(a => a.Label == name);

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static void Expose(Corpse __instance)
    {
        if (SinglePlayer()) return;
        checkedBy.TryGetValue(__instance, out var ids);
        Scribe_Collections.Look(ref ids, "mpCarrionChecked", LookMode.Value);
        if (Scribe.mode == LoadSaveMode.LoadingVars && ids != null) checkedBy.Add(__instance, ids);
    }

    private static bool Check(MapComponent __instance)
    {
        if (SinglePlayer()) return true;
        var map = __instance.map;
        int now = Find.TickManager.TicksGame;
        if ((now + map.uniqueID) % 250 != 0) return false;
        var rules = options();
        bool enable = (bool)allow.GetValue(rules);
        bool message = (bool)notify.GetValue(rules);
        if (!enable && !message) return false;
        var candidates = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
            .Where(c => now - c.timeOfDeath > 2000 && c.GetRotStage() == RotStage.Fresh && !c.Fogged())
            .OrderBy(c => c.thingIDNumber).ToArray();
        if (candidates.Length == 0) return false;
        var previous = settings.GetValue(__instance);
        settings.SetValue(__instance, rules);
        try
        {
            string name = ((string)area.GetValue(rules))?.Trim();
            foreach (int id in map.MpComp().factionData.Keys)
            {
                var faction = Find.FactionManager.GetById(id);
                if (!PlayerRelations.Player(faction)) continue;
                using var scope = new FactionMapScope(map, faction);
                if ((bool)pause.GetValue(rules) && GenHostility.AnyHostileActiveThreatTo(map, faction)) continue;
                if (!string.IsNullOrEmpty(name) && NamedArea(map.areaManager, name) == null) continue;
                foreach (var corpse in candidates)
                {
                    if (PlayerRelations.Pair(corpse.InnerPawn?.Faction, faction) ||
                        checkedBy.TryGetValue(corpse, out var ids) && ids.Contains(id) ||
                        !(bool)evaluate.Invoke(__instance, [corpse, faction, now])) continue;
                    if (enable) corpse.SetForbidden(false, false);
                    checkedBy.GetOrCreateValue(corpse).Add(id);
                    if (message && Multiplayer.RealPlayerFaction == faction)
                        Messages.Message("FreshCarrionSpotted".Translate(corpse.LabelShort), corpse,
                            MessageTypeDefOf.NeutralEvent, historical: false);
                }
            }
        }
        finally { settings.SetValue(__instance, previous); }
        return false;
    }
}
