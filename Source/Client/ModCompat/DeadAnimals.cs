using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class DeadAnimals
{
    private static readonly ConditionalWeakTable<Corpse, List<int>> checkedBy = new();

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(DeadAnimals));
        const string component = "AllowDeadAnimals.AllowDeadAnimalsMapComponent";
        plan.Add(component, "FinalizeInit", "Void()", prefix: nameof(SinglePlayer));
        plan.Add(component, "MapComponentTick", "Void()", prefix: nameof(Check));
        plan.Add(component, "ExposeData", "Void()", prefix: nameof(SinglePlayer));
        plan.Native(typeof(Corpse), nameof(Corpse.ExposeData), postfix: nameof(Expose));
        return plan;
    }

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
        foreach (var corpse in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
                     .OrderBy(c => c.thingIDNumber))
        {
            if (corpse.InnerPawn?.RaceProps is not { Animal: true, Insect: false, IsAnomalyEntity: false } ||
                now - corpse.timeOfDeath <= 2000 || corpse.GetRotStage() != RotStage.Fresh || corpse.Fogged()) continue;
            var ids = checkedBy.GetOrCreateValue(corpse);
            bool notify = false;
            foreach (int id in map.MpComp().factionData.Keys)
            {
                if (ids.Contains(id)) continue;
                var faction = Find.FactionManager.GetById(id);
                if (!PlayerRelations.Player(faction) || PlayerRelations.Pair(corpse.InnerPawn.Faction, faction)) continue;
                ids.Add(id);
                using var scope = new FactionMapScope(map, faction);
                if (!corpse.IsForbidden(faction) || corpse.GetStatValue(StatDefOf.Mass) < 10f) continue;
                corpse.SetForbidden(false, false);
                notify = true;
            }
            if (notify) Messages.Message("FreshCarrionSpotted".Translate(corpse.LabelShort), corpse, MessageTypeDefOf.NeutralEvent);
        }
        return false;
    }
}
