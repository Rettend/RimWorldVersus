using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class ModPolicies
{
    private static bool SkipFolder() => false;
    private static bool NoAnomaly() => false;

    internal static void Check(Assembly game, Assembly mp, object caravan)
    {
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        void Set(object obj, string field, object value) => AccessTools.Field(obj.GetType(), field).SetValue(obj, value);
        object Call(string mod, string name, params object[] args) =>
            AccessTools.Method(mp.GetType("Multiplayer.Client.ModCompat." + mod, true), name).Invoke(null, args);
        void Require(bool ok, string action)
        {
            if (!ok) throw new Exception("Optional mod policy: " + action);
        }

        var session = AccessTools.Field(mp.GetType("Multiplayer.Client.Multiplayer", true), "session");
        var state = RuntimeHelpers.GetUninitializedObject(session.FieldType);
        var client = AccessTools.Field(session.FieldType, "client");
        var connection = client.FieldType.Assembly.GetType("Multiplayer.Common.LiteNetConnection", true);
        client.SetValue(state, RuntimeHelpers.GetUninitializedObject(connection));
        var scribe = AccessTools.Field(game.GetType("Verse.Scribe", true), "mode");
        var old = scribe.GetValue(null);
        // The native expansion check initializes ModsConfig from the player's profile.
        var harmony = new Harmony("tests.modpolicies");
        harmony.Patch(AccessTools.PropertyGetter(game.GetType("Verse.RaceProperties"), "IsAnomalyEntity"),
            prefix: new HarmonyMethod(typeof(ModPolicies), nameof(NoAnomaly)));
        try
        {
            scribe.SetValue(null, Enum.Parse(scribe.FieldType, "PostLoadInit"));
            Require((bool)Call("Hauling", "AllowUnload"), "single player keeps native reconstruction");
            Require(!(bool)Call("AlmostThere", "AtResume", 1f, 1f), "single player keeps strict comparison");
            Require((int)Call("MintMenus", "Recipes", 1) == 1, "single player keeps clone tab");
            Require(!(bool)Call("BetterSliders", "Bounded", false), "single player keeps slider preference");
            Require(!(bool)Call("Yart", "UseLetter", false) && (bool)Call("Yart", "UseLetter", true),
                "single player keeps research notification preference");
            // Stand in for the Workshop component without executing third-party code.
            var components = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(game.GetType("Verse.GameComponent")));
            var host = New("Verse.GameComponent_DebugTools");
            var colony = New("Verse.GameComponent_DebugTools");
            var other = New("Verse.GameComponent_OnetimeNotification");
            components.Add(other);
            components.Add(host);
            object[] select = [components, colony, -1];
            Call("Yart", "Select", select);
            Require(components.Count == 2 && components[0] == other && components[1] == colony, "select colony queue");
            components.RemoveAt(0);
            select[1] = host;
            Call("Yart", "Select", select);
            Require(components.Count == 1 && components[0] == host, "restore host queue after component removal");
            var message = (string)Call("ModPatches", "Refusal", (object)new[] { "Dubs Mint Menus", "Keyz' Allow Utilities" });
            Require(message.Contains("Dubs Mint Menus") && message.Contains("Keyz' Allow Utilities") &&
                message.Contains("Update Versus") && message.Contains("remove"), "named mod recovery instructions");
            var settings = mp.GetType("Multiplayer.Client.Util.MultiplayerModSettings", true);
            bool Locked(string id) => (bool)AccessTools.Method(settings, "Locked").Invoke(null, [id]);
            harmony.Patch(AccessTools.Method(game.GetType("Verse.GenFilePaths"), "FolderUnderSaveData"),
                prefix: new HarmonyMethod(typeof(ModPolicies), nameof(SkipFolder)));
            Require(!Locked("avilmask.commonsense"), "single player settings");
            session.SetValue(null, state);
            Require(!Locked("seohyeon.yart") && (bool)Call("Yart", "UseLetter", false) &&
                (bool)Call("Yart", "UseLetter", true) && !(bool)Call("Yart", "DevMode"),
                "local YART settings, deterministic letters and no dev progress");
            Console.WriteLine("CHECK YART queue switching, settings and dev controls");
            Require((bool)Call("BetterSliders", "Bounded", false), "multiplayer keeps slider bounds");
            Require(Call("Keyz", "DesignationEvent") == null, "finish-off designation ignores local shift");
            Require(Locked("duz.almosttherefork") && Locked("keyz182.keyzallowutilities") &&
                Locked("linnun.bettersliders"), "simulation settings locked");
            Require(Locked("avilmask.commonsense") && Locked("brrainz.achtung") &&
                !Locked("Jaxe.RimHUD") && !Locked("dubwise.dubsmintmenus"), "compared and ignored settings");
            Set(state, "replay", true);
            Require(!Locked("avilmask.commonsense"), "replay settings");
            Set(state, "replay", false);

            var item = New("Verse.ThingWithComps");
            Set(item, "def", New("Verse.ThingDef"));
            Set(item, "thingIDNumber", 91);
            Set(item, "mapIndexOrState", (sbyte)-1);
            var set = Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(game.GetType("Verse.Thing")));
            var count = set.GetType().GetProperty("Count");
            foreach (bool loaded in new[] { false, true })
            {
                Set(item, "mapIndexOrState", (sbyte)-1);
                set.GetType().GetMethod("Add").Invoke(set, [item]);
                if (loaded) Call("Hauling", "Reload", set);
                else Call("Hauling", "Register", item, set);
                Require((int)count.GetValue(set) == 1, "live hauled item");
                Set(item, "mapIndexOrState", (sbyte)-2);
                Call("Hauling", "Destroyed", item);
                Require((int)count.GetValue(set) == 0, "destroyed hauled item");
            }
            Console.WriteLine("POLICIES compared settings, visual options, replay and live/load haul cleanup");
            Require(!(bool)Call("Hauling", "AllowUnload"), "no unload while loading");
            scribe.SetValue(null, old);
            Require((bool)Call("Hauling", "AllowUnload"), "normal unloading");
            Require((bool)Call("AlmostThere", "AtResume", 1f, 1f) &&
                (bool)Call("AlmostThere", "AtResume", .6f, .6f) &&
                !(bool)Call("AlmostThere", "AtResume", .59f, .6f), "resume boundary");
            Require((int)Call("MintMenus", "Recipes", 1) == 0 &&
                (bool)Call("MintMenus", "UsePlantPicker", false), "local tab and plant settings");

            var map = New("Verse.Map");
            var pawns = New("Verse.MapPawns");
            Set(map, "mapPawns", pawns);
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(game.GetType("Verse.Pawn")));
            Set(pawns, "pawnsSpawned", list);
            var own = New("RimWorld.Faction");
            var rival = New("RimWorld.Faction");
            var relations = AccessTools.Field(own.GetType(), "relations");
            foreach (var faction in new[] { own, rival })
                relations.SetValue(faction, Activator.CreateInstance(relations.FieldType));
            var def = New("Verse.ThingDef");
            var race = New("Verse.RaceProperties");
            var flesh = New("RimWorld.FleshTypeDef");
            Set(flesh, "isOrganic", true);
            Set(race, "fleshType", flesh);
            Set(def, "race", race);
            object Pawn(int number, object faction)
            {
                var pawn = New("Verse.Pawn");
                Set(pawn, "factionInt", faction);
                Set(pawn, "thingIDNumber", number);
                Set(pawn, "def", def);
                return pawn;
            }
            var owner = Pawn(5, own);
            var first = Pawn(8, own);
            var last = Pawn(12, own);
            list.Add(last);
            list.Add(Pawn(1, rival));
            list.Add(first);
            object[] Candidates() => ((IEnumerable)Call("Animals", "Candidates", map, owner)).Cast<object>().ToArray();
            var result = Candidates();
            Require(result.Length == 2 && result[0] == first && result[1] == last, "pet faction and tie order");
            Set(first, "factionInt", rival);
            Require(Candidates().Single() == last, "pet transfers invalidate eligibility");
            var actor = AccessTools.Field(mp.GetType("Multiplayer.Client.TickPatch"), "currentExecutingCmdFaction");
            var player = New("RimWorld.FactionDef");
            Set(player, "isPlayer", true);
            Set(own, "def", player);
            Set(rival, "def", player);
            actor.SetValue(null, own);
            try
            {
                var control = New("RimWorld.Planet.FormCaravanComp");
                var controls = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(control.GetType().BaseType));
                controls.Add(control);
                Set(control, "parent", caravan);
                Set(caravan, "comps", controls);
                Set(caravan, "factionInt", own);
                Require((bool)Call("AlmostThere", "Owned", control), "caravan owner");
                Set(caravan, "factionInt", rival);
                Require(!(bool)Call("AlmostThere", "Owned", control), "caravan changed owner");
                Set(caravan, "factionInt", own);
                DialogSessions.Check(game, mp, caravan, own, rival, harmony);
                controls.Clear();
                Require(!(bool)Call("AlmostThere", "Owned", control), "component removed");

                var hunter = Pawn(15, own);
                var health = New("Verse.Pawn_HealthTracker");
                Set(hunter, "health", health);
                Set(hunter, "mapIndexOrState", (sbyte)0);
                Require(!(bool)Call("Keyz", "Owned", hunter), "party hunt dead pawn");
                var status = AccessTools.Field(health.GetType(), "healthState");
                status.SetValue(health, Enum.Parse(status.FieldType, "Mobile"));
                Require((bool)Call("Keyz", "Owned", hunter), "party hunt owner");
                Set(hunter, "factionInt", rival);
                Require(!(bool)Call("Keyz", "Owned", hunter), "party hunt changed owner");
                Set(hunter, "factionInt", own);
                Set(hunter, "mapIndexOrState", (sbyte)-1);
                Require(!(bool)Call("Keyz", "Owned", hunter), "party hunt despawned");

                var crop = New("Verse.ThingDef");
                var plant = New("RimWorld.PlantProperties");
                Set(plant, "pollution", Enum.Parse(game.GetType("RimWorld.Pollution"), "Any"));
                Set(plant, "sowTags", new List<string> { "Ground", "Hydroponic" });
                Set(crop, "category", Enum.Parse(game.GetType("Verse.ThingCategory"), "Plant"));
                Set(crop, "plant", plant);
                bool CanPlant(object target) => (bool)Call("MintMenus", "CanPlant", target, crop);

                var basin = New("RimWorld.Building_PlantGrower");
                var basinDef = New("Verse.ThingDef");
                var building = New("RimWorld.BuildingProperties");
                Set(building, "sowTag", "Hydroponic");
                Set(basinDef, "building", building);
                Set(basin, "def", basinDef);
                Set(basin, "mapIndexOrState", (sbyte)0);
                Set(basin, "factionInt", own);
                Require(CanPlant(basin), "owned basin");
                Set(building, "sowTag", "Unsupported");
                Require(!CanPlant(basin), "invalid crop");
                Set(building, "sowTag", "Hydroponic");
                Set(basin, "factionInt", rival);
                Require(!CanPlant(basin), "foreign basin");

                var world = AccessTools.Field(mp.GetType("Multiplayer.Client.Multiplayer"), "game").GetValue(null);
                var comp = ((IList)AccessTools.Field(world.GetType(), "mapComps").GetValue(world))[0];
                var data = RuntimeHelpers.GetUninitializedObject(mp.GetType("Multiplayer.Client.FactionMapData", true));
                var zones = New("Verse.ZoneManager");
                var zone = New("RimWorld.Zone_Growing");
                var all = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(game.GetType("Verse.Zone")));
                Set(zones, "map", AccessTools.Field(comp.GetType(), "map").GetValue(comp));
                Set(zones, "allZones", all);
                Set(zone, "zoneManager", zones);
                Set(data, "zoneManager", zones);
                Set(own, "loadID", 17);
                var factions = (IDictionary)AccessTools.Field(comp.GetType(), "factionData").GetValue(comp);
                factions.Add(17, data);
                Require(!CanPlant(zone), "deleted zone");
                all.Add(zone);
                Require(CanPlant(zone), "owned zone");
                actor.SetValue(null, rival);
                Require(!CanPlant(zone), "foreign zone");
            }
            finally { actor.SetValue(null, null); }
            Console.WriteLine("POLICIES load guard, caravan ownership and rest, Mint overrides and crops, live pet ownership and order");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            session.SetValue(null, null);
            scribe.SetValue(null, old);
        }
    }
}
