using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class CleaningLists
{
    internal static void Check(Assembly game, Assembly mp)
    {
        var cleaning = mp.GetType("Multiplayer.Client.ModCompat.Cleaning", true);
        var find = AccessTools.Method(cleaning, "FindArea");
        var update = AccessTools.Method(cleaning, "Update");
        var manager = Activator.CreateInstance(game.GetType("Verse.AreaManager"), new object[] { null });
        var areas = (IList)AccessTools.Field(manager.GetType(), "areas").GetValue(manager);
        var home = New("RimWorld.Area_Home", "ID", 1);
        var chosen = New("RimWorld.Area_Allowed", "ID", 17);
        areas.Add(home);
        areas.Add(chosen);
        if (find.Invoke(null, [manager, -1]) != home || find.Invoke(null, [manager, 17]) != chosen)
            throw new Exception("Wrong cleaning area");
        areas.RemoveAt(1);
        if (find.Invoke(null, [manager, 17]) != null) throw new Exception("Deleted area still selected");

        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(game.GetType("Verse.Thing")));
        var filth = Enumerable.Range(1, 10000).Select(i => New("RimWorld.Filth", "thingIDNumber", i)).ToArray();
        foreach (var item in filth.Where((_, i) => i % 2 == 0).Concat(filth.Where((_, i) => i % 2 != 0)))
            update.Invoke(null, [list, item, true]);
        foreach (var item in filth) update.Invoke(null, [list, item, true]);
        if (list.Count != filth.Length) throw new Exception("Duplicate filth");
        for (int i = filth.Length - 1; i >= 0; i--)
        {
            if (list[i] != filth[i]) throw new Exception("Unstable filth order");
            update.Invoke(null, [list, filth[i], false]);
        }
        if (list.Count != 0) throw new Exception("Stale filth");
        Console.WriteLine("CLEANING Home, deletion, ordered insert, duplicate and removal: 10000 items");

        object New(string name, string field, int value)
        {
            var obj = RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
            AccessTools.Field(obj.GetType(), field).SetValue(obj, value);
            return obj;
        }
    }
}