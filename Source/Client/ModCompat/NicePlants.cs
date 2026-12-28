using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class NicePlants
{
    internal static bool Active { get; private set; }

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(NicePlants));
        plan.Add("NicePlantsMenu.Patch_Command_SetPlantToGrow", "Prefix", "static Boolean()",
            reads: [plan.Filter("NicePlantsMenu.Settings", "EnableMod", 1, nameof(Enabled))]);
        plan.Add("NicePlantsMenu.Dialog_PlantBrowser", "SetPlantDefToGrow", "static Void(List`1,ThingDef)", prefix: nameof(Order));
        plan.sync = AccessTools.Method(typeof(NicePlants), nameof(Plant));
        Active = true;
        return plan;
    }

    private static bool Enabled(bool value) => Multiplayer.Client == null ? value : !MintMenus.MintPlantShortcut;

    private static bool Order(List<IPlantToGrowSettable> __0, ThingDef __1)
    {
        if (Multiplayer.Client == null) return true;
        foreach (var zone in __0)
            if (MintMenus.CanPlant(zone, __1)) Plant(zone, __1);
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Plant(IPlantToGrowSettable zone, ThingDef plant)
    {
        if (MintMenus.CanPlant(zone, plant)) zone.SetPlantDefToGrow(plant);
    }
}
