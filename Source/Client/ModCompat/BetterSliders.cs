using System;
using System.Reflection;

namespace Multiplayer.Client.ModCompat;

internal static class BetterSliders
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(BetterSliders));
        // The previous release always applied the game's bounds.
        if (assembly.ManifestModule.ModuleVersionId == new Guid("d0808138-b0b6-4308-b546-f743e5717ffd")) return plan;

        const string root = "SirRandoo.BetterSliders.";
        const string entry = root + "Entities.NumberEntryController";
        const string patches = root + "HarmonyPatches.ExpandedSlider";
        ModPatches.Read Clamp(int count) => plan.Filter(root + "SliderSettings", "ClampValues", count, nameof(Bounded));
        plan.Add(entry, "Draw", "Void(Single&,Single,Single)", reads: [Clamp(2)]);
        plan.Add(entry, "Draw", "Void(Single&,Single&,Single,Single)", reads: [Clamp(2)]);
        plan.Add(entry, "Draw", "Void(Int32&,Int32&,Int32,Int32)", reads: [Clamp(2)]);
        plan.Add(patches + "Float", "Postfix", "static Void(Rect,FloatRange&,Single,Single,ToStringStyle,NumberEntryController&)",
            reads: [Clamp(1)]);
        plan.Add(patches + "Int", "Postfix", "static Void(Rect,IntRange&,Int32,Int32,NumberEntryController&)",
            reads: [Clamp(1)]);
        return plan;
    }

    private static bool Bounded(bool enabled) => Multiplayer.Client != null || enabled;
}
