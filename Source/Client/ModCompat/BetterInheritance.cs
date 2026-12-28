using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class BetterInheritance
{
    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(BetterInheritance));
        var settings = assembly.GetType("BGInheritance.BGInheritance", true);
        plan.Add("BGInheritance.GeneFunctions", "GetChildGenes", "static List`1(Pawn_GeneTracker,Pawn_GeneTracker)",
            change: il =>
            {
                FixedPawnSettings.Pin(il, settings);
                ModPatches.Replace(il, OpCodes.Call, "RimWorld.Faction.get_OfPlayer", 1,
                    AccessTools.Method(typeof(BetterInheritance), nameof(Parent)), addPawn: true);
            });
        // Keep the game's name and icon: the alternate name is assembled from local translations.
        plan.Add("BGInheritance.XenotypeHandling", "SetXenotypIconEtc", "static Void(Pawn,List`1)", nameof(SinglePlayer));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;

    private static Faction Parent(Pawn_GeneTracker genes) => SinglePlayer() ? Faction.OfPlayer :
        genes.pawn.Faction ?? Find.FactionManager.AllFactions.Where(PlayerRelations.Player).OrderBy(f => f.loadID).FirstOrDefault();
}
