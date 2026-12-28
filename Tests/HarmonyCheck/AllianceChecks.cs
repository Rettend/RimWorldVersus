using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class AllianceChecks
{
    internal static void Items(Assembly game, Assembly mp)
    {
        var type = mp.GetType("Multiplayer.Client.CustomFactionMapData", true);
        var item = RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.Corpse"));
        AccessTools.Field(item.GetType(), "def").SetValue(item, RuntimeHelpers.GetUninitializedObject(game.GetType("Verse.ThingDef")));
        AccessTools.Field(item.GetType(), "thingIDNumber").SetValue(item, 17);
        var a = Activator.CreateInstance(type, new object[] { null });
        var b = Activator.CreateInstance(type, new object[] { null });
        bool Set(object data, bool allowed, bool borrowed = false) =>
            (bool)AccessTools.Method(type, "SetAllowed").Invoke(data, [item, allowed, borrowed]);
        bool Shares(object data) => (bool)AccessTools.Method(type, "CanShare").Invoke(data, [item]);

        if (!Set(a, true) || !Shares(a) || !Set(b, true, true) || Shares(b) ||
            Set(a, true, true) || !Shares(a) || !Set(b, false, true) || !Shares(a) ||
            !Set(b, true) || !Shares(b) || !Set(b, false) || Shares(b))
            throw new Exception("Wrong direct-alliance item access");
        Console.WriteLine("ALLIES corpse access, no relay, owner retention, revoke and reuse");
    }
}
