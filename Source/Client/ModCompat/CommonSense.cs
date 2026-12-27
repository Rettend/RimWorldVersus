using System;
using System.Reflection;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class CommonSense
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        const string Patches = "CommonSense.Patches.";
        var plan = new ModPatches(assembly, typeof(CommonSense));
        ModPatches.Read Disabled(string field) => plan.Filter("CommonSense.Settings", field, 1, nameof(Enabled));

        plan.Add("CommonSense.Utility", "DrawThingRow", "static Boolean(Object,Single&,Single&,Thing,Boolean)",
            reads: [Disabled("gui_manual_unload")]);
        plan.Add("CommonSense.CompUnloadChecker", "GetFirstMarked", "static Thing(Pawn)",
            reads: [Disabled("gui_manual_unload")]);
        plan.Add(Patches + "RPGStyleInventory_PopupMenu_CommonSensePatch", "Postfix",
            "static Void(Object,List`1,Pawn,Thing,Boolean)", reads: [Disabled("gui_manual_unload")]);
        plan.Add(Patches + "RPGStyleInventory_DrawSlotIcons_CommonSensePatch", "Postfix",
            "static Void(Object,Thing,Rect,Single&,Single&)", prefix: nameof(SinglePlayer));

        plan.Add(Patches + "ThingMaker_MakeThing_CommonSensePatch", "Postfix", "static Void(Thing,ThingDef)",
            reads: [Disabled("add_meal_ingredients")]);
        foreach (var patch in new[] { "GenRecipe_MakeRecipeProducts", "GenRecipe_TryDispenseFood", "Thing_SplitOff" })
            plan.Add(Patches + patch + "_CommonSensePatch", "ClearIngs",
                patch == "Thing_SplitOff" ? "static Void(Thing)" : "static Void(CompIngredients)", prefix: nameof(SinglePlayer));

        const string comp = "CommonSense.DoCleanComp";
        if (assembly.GetType(comp, true).BaseType?.FullName != typeof(ThingComp).FullName)
            throw new InvalidOperationException(comp + " must be a ThingComp");
        plan.Add(comp, "<CompGetGizmosExtra>b__4_1", "Void()", prefix: nameof(Spawned));
        plan.sync = plan.targets[^1].method;
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static bool Enabled(bool enabled) => enabled && SinglePlayer();
    private static bool Spawned(ThingComp __instance) => SinglePlayer() || __instance.parent?.Spawned == true;
}