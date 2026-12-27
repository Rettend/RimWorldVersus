using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class GrowthSessions
{
    internal static void Check(Assembly game, Assembly mp)
    {
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        object Init(object obj, string field)
        {
            var info = AccessTools.Field(obj.GetType(), field);
            var value = RuntimeHelpers.GetUninitializedObject(info.FieldType);
            info.SetValue(obj, value);
            return value;
        }

        var current = New("Verse.Game");
        AccessTools.Field(game.GetType("Verse.Current"), "gameInt").SetValue(null, current);
        var map = New("Verse.Map");
        var maps = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(map.GetType()));
        maps.Add(map);
        Set(current, "maps", maps);

        var state = RuntimeHelpers.GetUninitializedObject(mp.GetType("Multiplayer.Client.MultiplayerGame", true));
        AccessTools.Field(mp.GetType("Multiplayer.Client.Multiplayer"), "game").SetValue(null, state);
        Init(state, "gameComp");
        var world = Init(state, "worldComp");
        var manager = mp.GetType("Multiplayer.Client.Persistent.SessionManager", true);
        Set(world, "sessionManager", Activator.CreateInstance(manager, [null]));
        var comp = Activator.CreateInstance(mp.GetType("Multiplayer.Client.MultiplayerMapComp", true), [map]);
        var comps = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(comp.GetType()));
        comps.Add(comp);
        Set(state, "mapComps", comps);

        var session = mp.GetType("Multiplayer.Client.Persistent.GrowthMomentSession", true);
        var add = session.GetMethod("TryAddSession");
        var vat = New("RimWorld.Building_GrowthVat");
        var caravan = New("RimWorld.Planet.Caravan");
        var objects = Activator.CreateInstance(game.GetType("RimWorld.Planet.WorldObjectsHolder", true));
        Set(Init(current, "worldInt"), "worldObjects", objects);
        var spawned = AccessTools.Field(objects.GetType(), "worldObjectsHashSet").GetValue(objects);
        spawned.GetType().GetMethod("Add").Invoke(spawned, [caravan]);
        Set(vat, "mapIndexOrState", (sbyte)0);
        Set(vat, "holdingOwner", Container(map));
        foreach (var holder in new[] { vat, caravan })
        {
            var pawn = New("Verse.Pawn");
            Set(pawn, "mapIndexOrState", (sbyte)-1);
            Set(pawn, "holdingOwner", Container(holder));
            var letter = New("RimWorld.ChoiceLetter_GrowthMoment");
            Set(letter, "pawn", pawn);
            var result = add.Invoke(null, [letter]);
            var expected = holder == vat ? map : null;
            if (result == null || session.GetProperty("Map").GetValue(result) != expected)
                throw new Exception($"Wrong session location: {holder.GetType().Name}");
            Set(pawn, "holdingOwner", Container(holder == vat ? caravan : vat));
            if (result != add.Invoke(null, [letter])) throw new Exception("Duplicate growth session after moving child");
            Console.WriteLine($"GROWTH {holder.GetType().Name} session survives transfer");
        }

        object Container(object holder) => Activator.CreateInstance(game.GetType("Verse.ThingOwner`1", true)
            .MakeGenericType(game.GetType("Verse.Thing")), [holder]);
    }
}