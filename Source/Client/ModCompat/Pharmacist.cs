using System.Collections;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Pharmacist
{
    private static FieldInfo care, populations, categories;
    private static FieldInfo[] options;
    private static MethodInfo defaults;
    private static readonly ConditionalWeakTable<object, Policies> policies = new();

    private sealed class Policies
    {
        internal Dictionary<int, IExposable> tables = new();
        internal object baseline;
    }

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "Ceres.PharmacistReprescribed.";
        const string settings = root + "PharmacistSettings";
        const string tab = root + "MainTabWindow_Pharmacist";
        const string hooks = root + "HarmonyPatches.";
        var plan = new ModPatches(assembly, typeof(Pharmacist));
        defaults = plan.Method(settings, "SetDefaults", "static Void()");
        care = AccessTools.Field(assembly.GetType(settings, true), "CareSettings");
        populations = AccessTools.Field(care.FieldType, "_populationCare");
        categories = AccessTools.Field(assembly.GetType(settings + "+PopulationCare", true), "_populationCare");
        options = new[] { "_diseaseMargin", "_diseaseThreshold", "_minorWoundsThreshold", "_searchRadius" }
            .Select(name => AccessTools.Field(care.FieldType, name)).ToArray();
        if (populations == null || categories == null || options.Any(f => f == null))
            throw new MissingFieldException(settings);

        plan.Add(settings, "ExposeData", "Void()", postfix: nameof(Expose));
        plan.Add(tab, "DoWindowContents", "Void(Rect)", nameof(Draw), nameof(Send), nameof(Restore));
        plan.Add(tab, "CreateMedicalCareSelectionFloatMenu", "Void(Action`1)", nameof(Menu));
        plan.Add(hooks + "HealthAIUtility_Patch", "FindBestMedicine_Override", "static Boolean(Pawn,Pawn,Boolean,Thing&)",
            nameof(Medicine), finalizer: nameof(End));
        plan.Add(hooks + "HealthAIUtility_Patch", "ShouldEverReceiveMedicalCareFromPlayer_Postfix", "static Void(Pawn,Boolean&)",
            nameof(Begin), finalizer: nameof(End));
        plan.Add(hooks + "WorkGiver_DoBill_GetMedicalCareCategory", "Prefix", "static Boolean(Thing,MedicalCareCategory&)",
            nameof(Begin), finalizer: nameof(End));
        plan.sync = AccessTools.Method(typeof(Pharmacist), nameof(Change));
        return plan;
    }

    private static void Expose(object __instance)
    {
        if (Multiplayer.Client == null) return;
        var data = policies.GetOrCreateValue(__instance);
        Scribe_Collections.Look(ref data.tables, "versusCare", LookMode.Value, LookMode.Deep);
        data.tables ??= new();
        if (Scribe.mode == LoadSaveMode.PostLoadInit) data.baseline = care.GetValue(null);
    }

    private static Policies Current => policies.GetOrCreateValue(Find.World.GetComponent(care.DeclaringType));

    private static object Table(Faction owner)
    {
        var current = Current;
        current.baseline ??= care.GetValue(null);
        return owner != null && current.tables.TryGetValue(owner.loadID, out var saved) ? saved : current.baseline;
    }

    private static void Medicine(Pawn __1, out (Map map, object previous) __state) => Begin(__1, out __state);

    private static void Begin(Thing __0, out (Map map, object previous) __state)
    {
        __state = default;
        if (Multiplayer.Client == null || Find.World == null || __0 == null) return;
        var owner = (__0 as Pawn)?.HostFaction ?? __0.Faction;
        if (!PlayerRelations.Player(owner)) return;
        __state = (__0.MapHeld, care.GetValue(null));
        __state.map.PushFaction(owner, force: true);
        care.SetValue(null, Table(owner));
    }

    private static void End((Map map, object previous) __state)
    {
        if (__state.previous == null) return;
        care.SetValue(null, __state.previous);
        __state.map.PopFaction();
    }

    private static IEnumerable<(IDictionary row, object key)> Cells(object table)
    {
        var rows = (IDictionary)populations.GetValue(table);
        foreach (var population in Enum.GetValues(populations.FieldType.GenericTypeArguments[0]))
        {
            var row = (IDictionary)categories.GetValue(rows[population]);
            foreach (var severity in Enum.GetValues(categories.FieldType.GenericTypeArguments[0]))
                yield return (row, severity);
        }
    }

    private static IEnumerable<float> Values(object table)
    {
        foreach (var field in options) yield return Convert.ToSingle(field.GetValue(table));
        foreach (var (row, key) in Cells(table)) yield return (byte)(MedicalCareCategory)row[key];
    }

    private static void Write(object table, int index, float value)
    {
        if (index < 2) options[index].SetValue(table, value);
        else if (index < 4) options[index].SetValue(table, (int)value);
        else
        {
            var (row, key) = Cells(table).ElementAt(index - 4);
            row[key] = (MedicalCareCategory)(byte)value;
        }
    }

    private sealed record Edit(object previous, float[] before);

    // The tab writes even on repaint; give it a disposable copy, including deferred menu clicks.
    private static void Draw(out Edit __state)
    {
        __state = null;
        if (Multiplayer.Client == null) return;
        var before = Values(Table(Multiplayer.RealPlayerFaction)).ToArray();
        __state = new Edit(care.GetValue(null), before);
        Copy(before);
    }

    private static void Copy(float[] before)
    {
        defaults.Invoke(null, null);
        var copy = care.GetValue(null);
        for (int i = 0; i < options.Length; i++) Write(copy, i, before[i]);
        int cell = options.Length;
        foreach (var (row, key) in Cells(copy)) row[key] = (MedicalCareCategory)(byte)before[cell++];
    }

    private static void Menu(ref Action<MedicalCareCategory> __0)
    {
        if (Multiplayer.Client == null) return;
        var action = __0;
        var actor = Multiplayer.RealPlayerFaction;
        __0 = category =>
        {
            if (Multiplayer.RealPlayerFaction != actor) return;
            Draw(out var edit);
            try { action(category); Send(edit); }
            finally { Restore(edit); }
        };
    }

    private static void Send(Edit __state)
    {
        if (__state == null) return;
        int i = 0;
        foreach (var value in Values(care.GetValue(null)))
        {
            if (Math.Abs(value - __state.before[i]) > 0.00001f) Change(i, value);
            i++;
        }
    }

    private static void Restore(Edit __state)
    {
        if (__state != null) care.SetValue(null, __state.previous);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Change(int index, float value)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || index is < 0 or >= 34 || float.IsNaN(value)) return;
        if (index < 2 ? value is < 0 or > 1 : value != Math.Truncate(value) ||
            (index == 2 ? value is < 2 or > 20 : index == 3 ? value is < 2 or > 76 : value is < 0 or > 4)) return;
        var tables = Current.tables;
        if (!tables.TryGetValue(actor.loadID, out var table))
        {
            var previous = care.GetValue(null);
            try
            {
                Copy(Values(Table(actor)).ToArray());
                tables.Add(actor.loadID, table = (IExposable)care.GetValue(null));
            }
            finally { care.SetValue(null, previous); }
        }
        Write(table, index, value);
    }
}
