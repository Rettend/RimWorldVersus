using System;
using System.Reflection;
using Multiplayer.Client.AsyncTime;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class SmartSpeed : IExposable
{
    private static Func<SmartSpeed> host;
    private float normal = 1, fast = 3, superfast = 6, ultrafast = 15;
    private string slowdown = "Normal";

    internal static ModPatches Resolve(Assembly assembly)
    {
        var plan = new ModPatches(assembly, typeof(SmartSpeed));
        plan.Add("SmartSpeed.SmartSpeed_TickManager_TickRateMultiplier_PreAndPostfix", "ModifyTickRate",
            "static Boolean(Single&,Boolean,TickManager)", prefix: nameof(UseVotes));
        plan.Native(typeof(AsyncTimeComp), nameof(AsyncTimeComp.TickRateMultiplier), postfix: nameof(MapRate));
        plan.Native(typeof(AsyncWorldTimeComp), nameof(AsyncWorldTimeComp.TickRateMultiplier), postfix: nameof(WorldRate));
        plan.Native(typeof(AsyncTimeComp), nameof(AsyncTimeComp.ExposeData), postfix: nameof(SaveMap));
        plan.Native(typeof(AsyncWorldTimeComp), nameof(AsyncWorldTimeComp.ExposeData), postfix: nameof(SaveWorld));

        var settings = assembly.GetType("SmartSpeed.SmartSpeed_Settings", true);
        FieldInfo Field(string name) => settings.GetField(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingFieldException(settings.FullName, name);
        var normal = Field("normalSpeed");
        var fast = Field("fastSpeed");
        var superfast = Field("superfastSpeed");
        var ultrafast = Field("ultrafastSpeed");
        var mode = Field("currSetting");
        host = HostSettings.Register("mpSmartSpeed", () => new SmartSpeed
        {
            normal = (float)normal.GetValue(null),
            fast = (float)fast.GetValue(null),
            superfast = (float)superfast.GetValue(null),
            ultrafast = (float)ultrafast.GetValue(null),
            slowdown = mode.GetValue(null).ToString()
        }, () => new SmartSpeed());
        return plan;
    }

    public void ExposeData()
    {
        Scribe_Values.Look(ref normal, "normal", 1f);
        Scribe_Values.Look(ref fast, "fast", 3f);
        Scribe_Values.Look(ref superfast, "superfast", 6f);
        Scribe_Values.Look(ref ultrafast, "ultrafast", 15f);
        Scribe_Values.Look(ref slowdown, "slowdown", "Normal");
    }

    private static bool UseVotes(ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = true;
        return false;
    }

    private float Rate(TimeSpeed speed, bool idle, bool forced)
    {
        float rate = speed switch
        {
            TimeSpeed.Fast => fast,
            TimeSpeed.Superfast => idle ? superfast * 2 : superfast,
            TimeSpeed.Ultrafast => ultrafast,
            _ => normal
        };
        if (forced)
            rate = slowdown switch
            {
                "Slow" => normal / 2,
                "Fast" => normal * 2,
                "Half" => rate / 2,
                "Ignore" => rate,
                _ => normal
            };
        // A single server tick runs the entire batch before processing another command.
        return float.IsFinite(rate) ? Math.Clamp(rate, 0.05f, 50f) : 1f;
    }

    private static void MapRate(AsyncTimeComp __instance, TimeSpeed __0, bool ___nothingHappeningCached, ref float __result)
    {
        if (__result > 0) __result = host().Rate(__0, ___nothingHappeningCached,
            __instance.mapTicks < __instance.slower.forceNormalSpeedUntil);
    }

    private static void WorldRate(TimeSpeed __0, ref float __result)
    {
        if (__result > 0) __result = host().Rate(__0, false, false);
    }

    private static void SaveMap(AsyncTimeComp __instance, ref bool ___nothingHappeningCached)
    {
        SaveProgress(__instance);
        Scribe_Values.Look(ref __instance.slower.forceNormalSpeedUntil, "mpSmartSpeedUntil");
        Scribe_Values.Look(ref ___nothingHappeningCached, "mpSmartSpeedIdle");
    }

    private static void SaveWorld(AsyncWorldTimeComp __instance) => SaveProgress(__instance);

    private static void SaveProgress(ITickable clock)
    {
        int bits = BitConverter.SingleToInt32Bits(clock.TimeToTickThrough);
        Scribe_Values.Look(ref bits, "mpSmartSpeedProgress");
        if (Scribe.mode == LoadSaveMode.LoadingVars) clock.TimeToTickThrough = BitConverter.Int32BitsToSingle(bits);
    }
}
