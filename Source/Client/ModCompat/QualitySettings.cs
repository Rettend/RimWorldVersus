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
using UnityEngine;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class QualityRules : IExposable
{
    internal bool useMap = true;
    internal readonly Dictionary<string, int> values = new();

    public void ExposeData()
    {
        Scribe_Values.Look(ref useMap, "useMap", true);
        foreach (var key in QualityBuilder.Fields.Keys)
        {
            int value = values.GetValueOrDefault(key);
            Scribe_Values.Look(ref value, key, 0, true);
            if (Scribe.mode == LoadSaveMode.LoadingVars) values[key] = value;
        }
    }

    internal QualityRules Copy()
    {
        var result = new QualityRules { useMap = useMap };
        foreach (var pair in values) result.values.Add(pair.Key, pair.Value);
        return result;
    }
}

internal static partial class QualityBuilder
{
    private const string Builder = "bestConstructorOverride", MinimumQuality = "defaultMinQualitySetting";
    internal static readonly Dictionary<string, PropertyInfo> Fields = new();
    private static Type modType, settingsType, mapType;
    private static PropertyInfo mapOptions, useMap;
    private static FieldInfo mapSelected, selectedSettings;
    private static Func<QualityRules> host;
    private static readonly ConditionalWeakTable<object, FactionMapData> drafts = new();
    [ThreadStatic] private static Editor drawing;

    internal static bool Active => host != null;

    internal static bool CanEdit(Mod mod) => Active && mod?.GetType() == modType && Multiplayer.InInterface &&
        !Multiplayer.IsReplay && Data(Find.CurrentMap, Multiplayer.RealPlayerFaction) != null;

    private static void PrepareSettings(ModPatches plan, Assembly assembly)
    {
        const string mod = "QualityBuilder.QualityBuilderMod";
        const string settings = mod + "Settings";
        const string map = "QualityBuilder.QualityBuilder_MapComponent";
        modType = assembly.GetType(mod, true);
        settingsType = assembly.GetType(settings, true);
        mapType = assembly.GetType(map, true);
        PropertyInfo Property(Type owner, string name, Type type) => owner.GetProperty(name) is { CanRead: true, CanWrite: true } p &&
            p.PropertyType == type ? p : throw new MissingMemberException(owner.FullName, name);
        void Add(string name, Type type) => Fields.Add(name, Property(settingsType, name, type));
        Add(Builder, typeof(Pawn));
        Add(MinimumQuality, typeof(QualityCategory));
        Add("defaultUseQualityBuilder", typeof(bool));
        Add("gizmoOnBlueprintsOnly", typeof(bool));
        Add("excludeMechsFromSkilledBuilds", typeof(bool));
        Add("skillDifferenceFromBestBuilder", typeof(int));
        Add("ignoreQualityBuilderAtSkill", typeof(int));
        Add("maxQualityRebuildAttempts", typeof(int));
        mapOptions = Property(mapType, "settings", settingsType);
        useMap = Property(mapType, "useMapSettings", typeof(bool));
        mapSelected = AccessTools.Field(modType, "isCurentMapSelected");
        selectedSettings = AccessTools.Field(modType, "currentSelectedSetting");
        if (mapSelected?.FieldType != typeof(bool) || selectedSettings?.FieldType != settingsType ||
            mapType.GetConstructor([typeof(Map)]) == null) throw new InvalidOperationException("QualityBuilder editor changed");

        plan.Add(mod, "DoSettingsWindowContents", "Void(Rect)", prefix: nameof(BeginEdit),
            postfix: nameof(Submit), finalizer: nameof(EndEdit));
        plan.Add(mod, "WriteSettings", "Void()", prefix: nameof(SinglePlayer));
        plan.Add(mod, "doSelectedSettingsRow", "Void(Listing_Standard)", prefix: nameof(SinglePlayer));
        plan.Add(map, "getAndEnsure", "static QualityBuilder_MapComponent(Map)", prefix: nameof(Draft));
        plan.Add(settings, "areDefaultSettingsActive", "static Boolean(Map)", prefix: nameof(DefaultStatus));
        plan.Add(settings, "set_bestConstructorOverride", "Void(Pawn)", prefix: nameof(SelectBuilder));
        plan.Add(settings, "set_defaultMinQualitySetting", "Void(QualityCategory)", prefix: nameof(SelectQuality));
        plan.Add(mod, "buildOverrideBestConstructorFloatMenu", "Void()", change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "Verse.MapPawns.get_AllPawns", 1,
                AccessTools.Method(typeof(QualityBuilder), nameof(Builders))));
        var global = plan.Method("QualityBuilder.QualityBuilderGlobalModSettings", "getSettings", "static QualityBuilderModSettings()");
        host = HostSettings.Register("mpQualityDefaults", () => ReadRules(global.Invoke(null, null)),
            () => ReadRules(Activator.CreateInstance(settingsType)));
    }

    private static QualityRules ReadRules(object settings)
    {
        var result = new QualityRules();
        foreach (var (key, property) in Fields)
            result.values[key] = key == Builder ? -1 : Convert.ToInt32(property.GetValue(settings));
        return result;
    }

    private static FactionMapData Data(Map map, Faction faction) => PlayerRelations.Player(faction) &&
        map?.MpComp() is { } comp && comp.factionData.TryGetValue(faction.loadID, out var data) ? data : null;

    private static QualityRules Rules(Map map) => Data(map, Faction.OfPlayer)?.qualityRules is { useMap: true } rules ? rules : host();
    private static QualityCategory Minimum(Map map) => (QualityCategory)Rules(map).values[MinimumQuality];

    private static bool Candidate(Pawn pawn, Faction owner) => pawn is { Spawned: true, Dead: false, IsPrisoner: false } &&
        pawn.Faction == owner && pawn.IsColonist && pawn.workSettings?.WorkIsActive(WorkTypeDefOf.Construction) == true;

    private static List<Pawn> Builders(MapPawns pawns) => SinglePlayer() ? pawns.AllPawns :
        pawns.AllPawnsSpawned.Where(p => Candidate(p, Multiplayer.RealPlayerFaction)).ToList();

    private static Pawn FindBuilder(Map map, Faction owner, int id) => id < 0 ? null :
        map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id && Candidate(p, owner));

    private static object Materialize(Map map, QualityRules rules)
    {
        var settings = Activator.CreateInstance(settingsType);
        foreach (var (key, property) in Fields)
        {
            int value = rules.values[key];
            object option = key switch
            {
                Builder => FindBuilder(map, Faction.OfPlayer, value),
                MinimumQuality => (QualityCategory)value,
                _ when property.PropertyType == typeof(bool) => value != 0,
                _ => value
            };
            property.SetValue(settings, option);
        }
        return settings;
    }

    private static bool Settings(Map __0, ref object __result)
    {
        if (SinglePlayer()) return true;
        __result = Materialize(__0, Rules(__0));
        return false;
    }

    private sealed record Editor(FactionMapData Data, QualityRules Rules, object Component, object Options,
        bool PreviousMap, object PreviousSettings, bool Input);

    private static bool BeginEdit(Mod __instance, out Editor __state)
    {
        __state = null;
        if (SinglePlayer()) return true;
        if (!CanEdit(__instance)) return false;
        var map = Find.CurrentMap;
        var data = Data(map, Multiplayer.RealPlayerFaction);
        var rules = data.qualityRules ?? host();
        var options = Materialize(map, rules);
        var draft = Activator.CreateInstance(mapType, map);
        mapOptions.SetValue(draft, options);
        useMap.SetValue(draft, rules.useMap);
        drafts.Add(options, data);
        drawing = __state = new Editor(data, rules, draft, options, (bool)mapSelected.GetValue(__instance),
            selectedSettings.GetValue(__instance), Event.current.type is EventType.MouseDown or EventType.MouseDrag or EventType.MouseUp);
        mapSelected.SetValue(__instance, true);
        return true;
    }

    private static bool Draft(Map __0, ref object __result)
    {
        if (drawing == null || drawing.Data.map != __0) return true;
        __result = drawing.Component;
        return false;
    }

    private static bool DefaultStatus(Map __0, ref bool __result)
    {
        if (SinglePlayer()) return true;
        __result = Data(__0, Faction.OfPlayer)?.qualityRules?.useMap == false;
        return false;
    }

    private static void Submit(Editor __state)
    {
        if (__state is not { Input: true } edit) return;
        bool selected = (bool)useMap.GetValue(edit.Component);
        if (selected != edit.Rules.useMap) Configure(edit.Data.map, "useMap", selected ? 1 : 0);
        foreach (var (key, property) in Fields)
        {
            if (key is Builder or MinimumQuality) continue;
            int value = Convert.ToInt32(property.GetValue(edit.Options));
            int previous = edit.Rules.values[key];
            if (value == previous) continue;
            if (key == "skillDifferenceFromBestBuilder" && best(edit.Data.map) is > 0 and var maximum &&
                value == Math.Min(previous, maximum)) continue;
            Configure(edit.Data.map, key, value);
        }
    }

    private static void EndEdit(Mod __instance, Editor __state)
    {
        if (__state == null) return;
        drawing = null;
        mapSelected.SetValue(__instance, __state.PreviousMap);
        selectedSettings.SetValue(__instance, __state.PreviousSettings);
    }

    // Float menu callbacks outlive the frame that drew their settings window.
    private static bool SelectBuilder(object __instance, Pawn __0) => Select(__instance, Builder, __0?.thingIDNumber ?? -1);
    private static bool SelectQuality(object __instance, QualityCategory __0) => Select(__instance, MinimumQuality, (int)__0);

    private static bool Select(object options, string key, int value)
    {
        if (SinglePlayer() || !drafts.TryGetValue(options, out var data)) return true;
        if (Multiplayer.ShouldSync && Data(data.map, Multiplayer.RealPlayerFaction) == data)
            Configure(data.map, key, value);
        return false;
    }

    [SyncMethod]
    private static void Configure(Map map, string key, int value)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!Active || Data(map, actor) is not { } data || map.zoneManager != data.zoneManager ||
            key == null || key != "useMap" && !Fields.ContainsKey(key)) return;
        bool valid = key switch
        {
            Builder => value == -1 || FindBuilder(map, actor, value) != null,
            MinimumQuality => value is >= 0 and <= (int)QualityCategory.Legendary,
            "maxQualityRebuildAttempts" => value is >= 1 and <= 20 or int.MaxValue,
            "skillDifferenceFromBestBuilder" or "ignoreQualityBuilderAtSkill" => value is >= 0 and <= 20,
            _ => value is 0 or 1
        };
        if (!valid) return;
        var rules = data.qualityRules ??= host().Copy();
        if (key == "useMap") rules.useMap = value != 0;
        else rules.values[key] = value;
    }
}
