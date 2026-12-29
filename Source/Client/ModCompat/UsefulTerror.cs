using System;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class UsefulTerror : IExposable
{
    private static Func<UsefulTerror> host;
    private static Func<Pawn, float> calculate;
    private float rebellion = 1f, escape = 1f, suppression = 1f;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "UsefulTerror.";
        const string settings = root + "Settings";
        const string slaves = root + "SlaveRebellionUtility_Patches";
        var plan = new ModPatches(assembly, typeof(UsefulTerror));
        plan.Add(root + "Need_Suppression_CanBeSuppressedNow", "CanBeSuppressedNow",
            "static Void(Need_Suppression&,Pawn&,Boolean&)", reads: [
                plan.Filter(settings, "SuppressionLevel", 2, nameof(Suppression))]);
        plan.Add(root + "PrisonBreakUtility_InitiatePrisonBreakMtbDays", "InitiatePrisonBreakMtbDays",
            "static Void(Single&,Pawn,StringBuilder,Boolean)", reads: [
                plan.Filter(settings, "PrisonBreakMultiplier", 2, nameof(Escape))]);
        plan.Add(slaves, "InitiateSlaveRebellionMtbDaysHelper", "static Void(Pawn,Single&)", reads: [
            plan.Filter(settings, "RebellionMultiplier", 1, nameof(Rebellion))]);
        plan.Add(slaves, "GetSlaveRebellionMtbCalculationExplanation", "static Void(Pawn,String&)", reads: [
            plan.Filter(settings, "RebellionMultiplier", 2, nameof(Rebellion))]);
        plan.Native(typeof(SlaveRebellionUtility), nameof(SlaveRebellionUtility.InitiateSlaveRebellionMtbDays), nameof(Chance));
        var type = assembly.GetType(settings, true);
        float Read(string name) => (float)type.GetField(name).GetValue(null);
        host = HostSettings.Register("mpUsefulTerror", () => new UsefulTerror
        {
            rebellion = Read("RebellionMultiplier"),
            escape = Read("PrisonBreakMultiplier"),
            suppression = Read("SuppressionLevel")
        }, () => new UsefulTerror());
        return plan;
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref rebellion, "rebellion", 1f);
        Scribe_Values.Look(ref escape, "escape", 1f);
        Scribe_Values.Look(ref suppression, "suppression", 1f);
    }

    private static float Rebellion(float local) => Multiplayer.Client == null ? local : host().rebellion;
    private static float Escape(float local) => Multiplayer.Client == null ? local : host().escape;
    private static float Suppression(float local) => Multiplayer.Client == null ? local : host().suppression;

    // A tooltip can fill the vanilla per-tick cache before simulation under a different colony.
    private static bool Chance(Pawn __0, ref float __result)
    {
        if (Multiplayer.Client == null || !__0.IsSlave || __0.Map == null || !PlayerRelations.Player(__0.HostFaction))
            return true;
        using var scope = new FactionMapScope(__0.Map, __0.HostFaction);
        calculate ??= AccessTools.Method(typeof(SlaveRebellionUtility), "InitiateSlaveRebellionMtbDaysHelper")
            .CreateDelegate<Func<Pawn, float>>();
        __result = calculate(__0);
        return false;
    }
}
