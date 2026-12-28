using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class FacialAnimation
{
    private static readonly string[] parts = ["Head", "Brow", "Lid", "Eyeball", "Mouth", "Skin"];
    private static readonly Dictionary<Type, FieldInfo[]> fields = new();
    private static readonly ConditionalWeakTable<ThingComp, object[]> saved = new();
    private static FieldInfo settings;
    private static object fixedSettings;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "FacialAnimation.";
        const string editor = root + "NL_SelectPartWindow";
        var plan = new ModPatches(assembly, typeof(FacialAnimation));
        settings = AccessTools.Field(assembly.GetType(root + "FacialAnimationMod", true), "Settings");
        fixedSettings = Activator.CreateInstance(settings.FieldType);
        for (int i = 0; i < parts.Length; i++)
        {
            var type = assembly.GetType(root + parts[i] + "ControllerComp", true);
            FieldInfo Field(string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(name);
            fields[type] = i == 3 ? [Field("faceType"), Field("color"), Field("secondColor")] : [Field("faceType"), Field("color")];
            plan.Add(editor + "+<>c__DisplayClass43_" + i, "<DrawAnimationPawnParamFacial>b__" + (2 * i + 1),
                "Void(" + parts[i] + "TypeDef)", nameof(Part));
        }
        foreach (var (index, type) in new[] { (2, "HeadTypeDef"), (4, "HairDef"), (6, "BodyTypeDef") })
            plan.Add(editor + "+<>c__DisplayClass42_0", "<DrawAnimationPawnParamVanilla>b__" + index,
                "Void(" + type + ")", nameof(Style));

        plan.Add(editor, "DrawAnimationPawnParamVanilla", "static Boolean(Rect,Pawn)", nameof(Owned), change: il =>
            ModPatches.Replace(il, OpCodes.Callvirt, "RimWorld.Pawn_StoryTracker.set_HairColor", 1,
                AccessTools.Method(typeof(FacialAnimation), nameof(Hair))));
        plan.Add(editor, "DrawAnimationPawnParamFacial", "static Boolean(Rect,Pawn)", nameof(Owned), change: il =>
        {
            foreach (var name in new[] { "set_FaceColor", "set_FaceSecondColor" })
            {
                var setters = il.Where(c => c.opcode == OpCodes.Callvirt && (c.operand as MethodInfo)?.Name == name).ToArray();
                if (setters.Length != 2) throw new MissingMethodException(name);
                foreach (var setter in setters)
                {
                    setter.opcode = OpCodes.Call;
                    setter.operand = AccessTools.Method(typeof(FacialAnimation), name == "set_FaceColor" ? nameof(Left) : nameof(Right));
                }
            }
        });
        plan.Add(root + "FAHelper", "GetThoughts", "static List`1(Pawn)", nameof(Thoughts));
        plan.Add(root + "FaceAnimation", "Reset", "Void(Int32)", change: il =>
            ModPatches.Replace(il, OpCodes.Call, "Verse.Rand.Range", 1, AccessTools.Method(typeof(FacialAnimation), nameof(Interval))));
        plan.Add(root + "DrawFaceGraphicsComp", "CompRenderNodes", "List`1()", nameof(Render), finalizer: nameof(Finish));
        plan.Add(root + "HarmonyPatches", "PrefixCreateSnapshotOfPawn_HookForMods", "static Boolean(Pawn,Dictionary`2&)",
            nameof(NoSnapshot));
        plan.Native(typeof(ThingWithComps), nameof(ThingWithComps.ExposeData), nameof(Serialize), finalizer: nameof(Revert));
        plan.sync = AccessTools.Method(typeof(FacialAnimation), nameof(Change));
        return plan;
    }

    // GetAllMoodThoughts refreshes situational thoughts on whichever client draws first.
    private static bool Thoughts(Pawn __0, ref List<Thought> __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = __0?.needs?.mood?.thoughts?.memories?.Memories.Cast<Thought>().ToList() ?? new();
        return false;
    }

    private static bool NoSnapshot(ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = true;
        return false;
    }

    private static int Interval(int min, int max) => Multiplayer.Client == null ? Rand.Range(min, max) :
        min + (max - min) / 2;

    private static object[] Capture(ThingComp comp) => fields[comp.GetType()].Select(f => f.GetValue(comp)).ToArray();

    private static void Render(ThingComp __instance, out object __state)
    {
        __state = null;
        if (Multiplayer.Client == null || __instance.parent is not Pawn pawn) return;
        foreach (var comp in pawn.AllComps)
            if (fields.ContainsKey(comp.GetType())) saved.GetValue(comp, Capture);
        __state = settings.GetValue(null);
        settings.SetValue(null, fixedSettings);
        Rand.PushState(pawn.thingIDNumber);
    }

    private static void Finish(object __state)
    {
        if (__state == null) return;
        Rand.PopState();
        settings.SetValue(null, __state);
    }

    // Lazy texture initialization writes random parts into the same fields the mod saves.
    private static void Serialize(ThingWithComps __instance, out List<(ThingComp, object[])> __state)
    {
        __state = null;
        if (Multiplayer.Client == null || __instance is not Pawn pawn || Scribe.mode != LoadSaveMode.Saving) return;
        foreach (var comp in pawn.AllComps)
        {
            if (!saved.TryGetValue(comp, out var values)) continue;
            (__state ??= new()).Add((comp, Capture(comp)));
            Apply(comp, values);
        }
    }

    private static void Apply(ThingComp comp, object[] values)
    {
        var members = fields[comp.GetType()];
        for (int i = 0; i < members.Length; i++) members[i].SetValue(comp, values[i]);
    }

    private static void Revert(List<(ThingComp, object[])> __state)
    {
        if (__state != null)
            foreach (var (comp, values) in __state) Apply(comp, values);
    }

    private static bool Owned(Pawn __1) => Multiplayer.Client == null ||
        __1 is { Spawned: true, IsPrisoner: false } && __1.Faction == Multiplayer.RealPlayerFaction;

    private static bool Style(Pawn ___pawn, Def __0)
    {
        if (Multiplayer.Client == null) return true;
        Change(___pawn, __0 is HeadTypeDef ? 6 : __0 is HairDef ? 7 : 8, __0.defName, 0);
        return false;
    }

    private static bool Part(ThingComp ___comp, Def __0)
    {
        if (Multiplayer.Client == null) return true;
        int slot = Array.FindIndex(parts, p => ___comp.GetType().Name == p + "ControllerComp");
        var members = fields[___comp.GetType()];
        Change((Pawn)___comp.parent, slot, __0.defName, Pack((Color)members[1].GetValue(___comp)),
            slot == 3 ? Pack((Color)members[2].GetValue(___comp)) : 0);
        return false;
    }

    private static void Hair(Pawn_StoryTracker story, Color color)
    {
        if (Multiplayer.Client == null) story.HairColor = color;
        else Change(story.pawn, 9, null, Pack(color));
    }

    private static void Left(ThingComp comp, Color color) => Eye(comp, 1, color);
    private static void Right(ThingComp comp, Color color) => Eye(comp, 2, color);

    private static void Eye(ThingComp comp, int index, Color color)
    {
        if (Multiplayer.Client == null) fields[comp.GetType()][index].SetValue(comp, color);
        else
        {
            var members = fields[comp.GetType()];
            if (members[0].GetValue(comp) is Def face)
                Change((Pawn)comp.parent, 9 + index, face.defName, Pack(color), Pack((Color)members[3 - index].GetValue(comp)));
        }
    }

    private static int Pack(Color32 c) => c.r | c.g << 8 | c.b << 16 | c.a << 24;

    private static Color Unpack(int rgba) =>
        new Color32((byte)rgba, (byte)(rgba >> 8), (byte)(rgba >> 16), (byte)(rgba >> 24));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Change(Pawn pawn, int slot, string name, int rgba, int other = 0)
    {
        var actor = TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || pawn is not { Spawned: true, Dead: false, IsPrisoner: false, story: not null } ||
            pawn.Faction != actor || slot is < 0 or > 11 || slot != 9 && string.IsNullOrEmpty(name)) return;
        var color = Unpack(rgba);
        if (slot == 6)
        {
            var head = DefDatabase<HeadTypeDef>.GetNamedSilentFail(name);
            if (head == null || head.gender != pawn.gender) return;
            pawn.story.headType = head;
        }
        else if (slot == 7) pawn.story.hairDef = DefDatabase<HairDef>.GetNamedSilentFail(name) ?? pawn.story.hairDef;
        else if (slot == 8) pawn.story.bodyType = DefDatabase<BodyTypeDef>.GetNamedSilentFail(name) ?? pawn.story.bodyType;
        else if (slot == 9) pawn.story.HairColor = color;
        else
        {
            var part = parts[slot >= 10 ? 3 : slot] + "ControllerComp";
            var comp = pawn.AllComps.FirstOrDefault(c => c.GetType().Name == part && fields.ContainsKey(c.GetType()));
            if (comp == null) return;
            int index = slot >= 10 ? slot - 9 : 0;
            var members = fields[comp.GetType()];
            var face = GenDefDatabase.GetDefSilentFail(members[0].FieldType, name);
            if (face == null) return;
            var values = saved.GetValue(comp, Capture);
            if (index == 0 || values[0] == null)
            {
                values[0] = face;
                values[index == 2 ? 2 : 1] = color;
                if (values.Length == 3) values[index == 2 ? 1 : 2] = Unpack(other);
            }
            else values[index] = color;
            Apply(comp, values);
        }
        pawn.Drawer.renderer.SetAllGraphicsDirty();
        PortraitsCache.SetDirty(pawn);
    }
}
