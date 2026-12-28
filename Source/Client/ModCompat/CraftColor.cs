using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class CraftColor
{
    private static MethodInfo get, find, update, setStyle, afterLoad;
    private static readonly ConditionalWeakTable<object, object> loaded = new();
    private static ConstructorInfo constructor;
    private static FieldInfo bill, colorActive, styleActive, color, random, styles, currentStyle;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "CraftWithColor.";
        const string addition = root + "BillAddition";
        const string state = root + "State";
        var type = assembly.GetType(addition, true);
        var plan = new ModPatches(assembly, typeof(CraftColor));
        FieldInfo Field(string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(name);
        bill = Field("bill");
        colorActive = Field("colorActive");
        styleActive = Field("styleActive");
        color = Field("targetColor");
        random = Field("random");
        styles = Field("availableStyles");
        currentStyle = AccessTools.Field(assembly.GetType(addition + "+RandomStyle", true), "current")
            ?? throw new MissingFieldException("current");
        constructor = type.GetConstructor([typeof(Bill_Production)]) ?? throw new MissingMethodException(addition);
        find = plan.Method(state, "TryGetAddition", "static BillAddition(Bill)");
        plan.Add(state, "GetAddition", "static BillAddition(Bill_Production)", nameof(Preview));
        get = plan.targets[^1].method;
        plan.Add(state, "get_DefaultColor", "static Color()", nameof(DefaultColor));
        plan.Add(root + "DialogBillConfig_Patches", "DrawWidgets", "static Void(Rect,BillAddition,Single)",
            nameof(Begin), finalizer: nameof(End));
        plan.Add(addition, "set_TargetColor", "Void(Color)", nameof(ColorChoice));
        plan.Add(addition, "set_RandomColorType", "Void(RandomType)", nameof(RandomChoice));
        plan.Add(addition, "set_StyleSelection", "Void(StyleSetting)", nameof(StyleChoice));
        setStyle = plan.targets[^1].method;
        plan.Add(addition, "UpdateBill", "Void()", nameof(Simulation));
        update = plan.targets[^1].method;
        plan.Add(addition, "TriggerRandomColor", "Void()", nameof(Roll));
        plan.Add(addition, "SetBillAfterLoad", "Void(Bill_Production)", postfix: nameof(RestoreStyle));
        afterLoad = plan.targets[^1].method;
        plan.Add(addition, "ExposeData", "Void()", postfix: nameof(Loaded));
        plan.Add(addition, "CopyFrom", "Void(BillAddition)", postfix: nameof(CopyStyle));
        plan.Native(typeof(BillStack), nameof(BillStack.AddBill), nameof(FinalizePaste));
        plan.Add(addition + "+RandomColorAccessor", "For", "Nullable`1(RandomType,BillAddition)",
            nameof(BeginPreview), finalizer: nameof(EndPreview));
        plan.Add(addition, "get_Update", "Boolean()", nameof(SinglePlayer));
        plan.Add(state, "UpdateAll", "static Void()", nameof(Simulation));
        plan.Add(state, "TriggerRecolor", "static Void()", nameof(Simulation));
        foreach (var name in new[] { "Styling", "IdeoSymbols", "SwitchColor", "SwitchUseDye" })
            plan.Add(root + "MySettings", "get_" + name, "static Boolean()", nameof(SinglePlayer));
        foreach (var name in new[] { "RequireDye", "OnlyStandard" })
            plan.Add(root + "MySettings", "get_" + name, "static Boolean()", nameof(Enabled));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static void CopyStyle(object __instance, object __0)
    {
        if (!SinglePlayer()) styleActive.SetValue(__instance, styleActive.GetValue(__0));
    }

    private static void Loaded(object __instance)
    {
        if (!SinglePlayer() && Scribe.mode == LoadSaveMode.LoadingVars) loaded.GetOrCreateValue(__instance);
    }

    private static void FinalizePaste(BillStack __instance, Bill __0)
    {
        if (SinglePlayer() || !Multiplayer.ExecutingCmds || __0 is not Bill_Production production ||
            __instance.billGiver is not Building_WorkTable bench ||
            !NiceBills.Own(bench, TickPatch.currentExecutingCmdFaction)) return;
        var addition = find.Invoke(null, [production]);
        if (addition == null) return;
        if (loaded.Remove(addition)) afterLoad.Invoke(addition, [production]);
        update.Invoke(addition, null);
    }
    private static bool Simulation() => SinglePlayer() || !Multiplayer.InInterface;

    private static void BeginPreview(ref bool __state)
    {
        if (Multiplayer.InInterface) NiceBills.Begin(ref __state);
    }

    private static void EndPreview(bool __state) => NiceBills.End(__state);

    private static void RestoreStyle(object ___targetStyle, ThingStyleDef ___saveStyleDef)
    {
        if (!SinglePlayer() && currentStyle.DeclaringType.IsInstanceOfType(___targetStyle))
            currentStyle.SetValue(___targetStyle, ___saveStyleDef);
    }

    private static bool Enabled(ref bool __result)
    {
        if (SinglePlayer()) return true;
        __result = true;
        return false;
    }

    private static bool DefaultColor(ref Color __result)
    {
        if (SinglePlayer()) return true;
        __result = Color.white;
        return false;
    }

    private static bool Preview(Bill_Production __0, ref object __result)
    {
        if (Simulation()) return true;
        __result = find.Invoke(null, [__0]) ?? constructor.Invoke([__0]);
        return false;
    }

    private sealed record Flags(bool Dye, bool Style);

    private static void Begin(object __1, ref Flags __state)
    {
        if (Multiplayer.ShouldSync) __state = new Flags((bool)colorActive.GetValue(__1), (bool)styleActive.GetValue(__1));
    }

    private static void End(object __1, Flags __state)
    {
        if (__state == null) return;
        bool dye = (bool)colorActive.GetValue(__1);
        bool style = (bool)styleActive.GetValue(__1);
        colorActive.SetValue(__1, __state.Dye);
        styleActive.SetValue(__1, __state.Style);
        if (dye != __state.Dye) Send(__1, Choice.Dye, dye ? 1 : 0);
        if (style != __state.Style) Send(__1, Choice.Style, style ? 1 : 0);
    }

    private enum Choice { Dye, Style, Color, Random, Select }

    private static bool ColorChoice(object __instance, Color __0) => Send(__instance, Choice.Color, 0, __0);
    private static bool RandomChoice(object __instance, object __0) => Send(__instance, Choice.Random, (int)__0);

    private static bool StyleChoice(object __instance, object __0)
    {
        if (Simulation()) return true;
        return Send(__instance, Choice.Select, ((IList)styles.GetValue(__instance)).IndexOf(__0));
    }

    private static bool Send(object addition, Choice choice, int value, Color selected = default)
    {
        if (Simulation()) return true;
        if (Multiplayer.ShouldSync && bill.GetValue(addition) is Bill_Production target) Apply(target, choice, value, selected);
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Apply(Bill_Production target, Choice choice, int value, Color selected)
    {
        if (get == null || target.billStack?.billGiver is not Building_WorkTable bench ||
            !NiceBills.Own(bench, TickPatch.currentExecutingCmdFaction) || !bench.BillStack.Bills.Contains(target) ||
            target.recipe.ProducedThingDef == null) return;
        var addition = get.Invoke(null, [target]);
        switch (choice)
        {
            case Choice.Dye: colorActive.SetValue(addition, value != 0); break;
            case Choice.Style: styleActive.SetValue(addition, value != 0); break;
            case Choice.Color:
                color.SetValue(addition, selected);
                random.SetValue(addition, Enum.ToObject(random.FieldType, 0));
                break;
            case Choice.Random when value is >= 1 and <= 5:
                random.SetValue(addition, Enum.ToObject(random.FieldType, value));
                Roll(addition);
                break;
            case Choice.Select:
                var available = (IList)styles.GetValue(addition);
                if ((uint)value < available.Count) setStyle.Invoke(addition, [available[value]]);
                break;
        }
        update.Invoke(addition, null);
    }

    private static bool Roll(object __instance)
    {
        if (SinglePlayer()) return true;
        int mode = (int)random.GetValue(__instance);
        if (mode == 0 || Multiplayer.InInterface || bill.GetValue(__instance) is not Bill_Production target) return false;
        var actor = (target.billStack?.billGiver as Building)?.Faction;
        Color? next = mode switch
        {
            2 => actor?.ideos?.PrimaryIdeo?.ApparelColor,
            3 => target.Map?.mapPawns.FreeColonists.Where(p => p.Faction == actor).OrderBy(p => p.thingIDNumber)
                .Select(p => p.story?.favoriteColor?.color).Where(c => c.HasValue).RandomElementWithFallback(),
            5 => DefDatabase<ColorDef>.AllDefsListForReading.Where(d => d.colorType != ColorType.Hair)
                .Select(d => (Color?)d.color).RandomElementWithFallback(),
            _ => null
        };
        color.SetValue(__instance, next ?? Color.HSVToRGB(Rand.Value, Rand.Value, Rand.Value));
        return false;
    }
}
