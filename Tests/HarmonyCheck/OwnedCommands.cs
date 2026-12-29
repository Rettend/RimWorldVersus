using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class OwnedCommands
{
    static object Get(object obj, string name) => AccessTools.Field(obj.GetType(), name).GetValue(obj);
    static void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);

    static object selection, facilities;
    static bool incompatible;

    static bool Ideology(ref bool __result)
    {
        __result = incompatible;
        return false;
    }

    static IEnumerable<CodeInstruction> Fixture(IEnumerable<CodeInstruction> _, MethodBase __originalMethod)
    {
        var field = __originalMethod.Name == "get_Selector" ? nameof(selection) : nameof(facilities);
        yield return CodeInstruction.LoadField(typeof(OwnedCommands), field);
        yield return new CodeInstruction(OpCodes.Castclass, ((MethodInfo)__originalMethod).ReturnType);
        yield return new CodeInstruction(OpCodes.Ret);
    }

    static IEnumerable<CodeInstruction> Eligible(IEnumerable<CodeInstruction> _, MethodBase __originalMethod)
    {
        yield return new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(((MethodInfo)__originalMethod).ReturnType, "WasAccepted"));
        yield return new CodeInstruction(OpCodes.Ret);
    }

    internal static void Check(Assembly game, Assembly mp, IList handlers, object own, object rival, object caravan, Harmony harmony)
    {
        Type G(string name) => game.GetType(name, true);
        Type M(string name) => mp.GetType("Multiplayer.Client." + name, true);
        var methodRule = AccessTools.Method(M("Factions.CommandOwnership"), "Method");
        var fieldRule = AccessTools.Method(M("Factions.CommandOwnership"), "Field");
        var actor = AccessTools.Field(M("TickPatch"), "currentExecutingCmdFaction");
        var objects = new Dictionary<Type, object>();
        var pawnType = G("Verse.Pawn");
        var thingType = G("Verse.Thing");
        var compType = G("Verse.ThingComp");
        var assignmentType = G("RimWorld.CompAssignableToPawn");
        var guestType = G("RimWorld.Pawn_GuestTracker");
        var pawn = RuntimeHelpers.GetUninitializedObject(pawnType);
        var def = RuntimeHelpers.GetUninitializedObject(G("Verse.ThingDef"));
        Set(def, "defName", "Human");
        Set(pawn, "def", def);
        Set(pawn, "factionInt", own);
        Set(pawn, "mapIndexOrState", (sbyte)0);
        Set(pawn, "thingIDNumber", 108);
        var guest = RuntimeHelpers.GetUninitializedObject(guestType);
        var prisoner = RuntimeHelpers.GetUninitializedObject(pawnType);
        Set(prisoner, "factionInt", rival);
        Set(prisoner, "guest", guest);
        Set(guest, "pawn", prisoner);
        Set(guest, "hostFactionInt", own);
        var status = AccessTools.Field(guestType, "guestStatusInt");
        status.SetValue(guest, Enum.Parse(status.FieldType, "Prisoner"));
        var health = RuntimeHelpers.GetUninitializedObject(G("Verse.Pawn_HealthTracker"));
        var state = AccessTools.Field(health.GetType(), "healthState");
        state.SetValue(health, Enum.Parse(state.FieldType, "Mobile"));
        Set(pawn, "health", health);
        objects[pawnType] = pawn;
        objects[guestType] = guest;
        objects[own.GetType()] = own;
        objects[caravan.GetType()] = caravan;
        var pawns = Activator.CreateInstance(G("Verse.ThingOwner`1").MakeGenericType(pawnType), [caravan]);
        var traveler = RuntimeHelpers.GetUninitializedObject(pawnType);
        Set(traveler, "def", def);
        Set(traveler, "thingIDNumber", 109);
        Set(traveler, "factionInt", own);
        Set(traveler, "mapIndexOrState", (sbyte)-1);
        ((IList)Get(pawns, "innerList")).Add(traveler);
        Set(caravan, "pawns", pawns);
        Set(traveler, "holdingOwner", pawns);
        var world = AccessTools.PropertyGetter(G("Verse.Find"), "World").Invoke(null, null);
        var ui = RuntimeHelpers.GetUninitializedObject(G("RimWorld.WorldInterface"));
        var selector = Activator.CreateInstance(G("RimWorld.Planet.WorldSelector"));
        ((IList)Get(selector, "selected")).Add(caravan);
        Set(ui, "selector", selector);
        Set(world, "UI", ui);

        var gameState = AccessTools.Field(M("Multiplayer"), "game").GetValue(null);
        var comp = ((IList)Get(gameState, "mapComps"))[0];
        var map = Get(comp, "map");
        var zones = RuntimeHelpers.GetUninitializedObject(G("Verse.ZoneManager"));
        Set(zones, "map", map);
        var data = RuntimeHelpers.GetUninitializedObject(M("FactionMapData"));
        Set(data, "zoneManager", zones);
        Set(data, "colony", own);
        var residents = (IDictionary)Get(comp, "factionData");
        var previousLords = Get(map, "lordManager");
        var previousBuildings = Get(map, "listerBuildings");
        var lords = Make(G("Verse.AI.Group.LordManager"));
        Set(lords, "lords", Make(AccessTools.Field(lords.GetType(), "lords").FieldType));

        object Make(Type type)
        {
            if (objects.TryGetValue(type, out var cached)) return cached;
            if (type.IsValueType)
            {
                var data = Activator.CreateInstance(type);
                if (type.Name == "StylingData") Set(data, "pawn", pawn);
                return data;
            }
            if (type == typeof(string)) return "test";
            if (type.IsArray) return Array.CreateInstance(type.GetElementType(), 0);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
                return Activator.CreateInstance(type);
            if (type.Name == "PersistentDialog") return Make(M("PersistentDialog_NodeTree"));
            if (type.Name == "ThingFilterContext") return Activator.CreateInstance(M("TabStorageWrapper"), [Make(G("RimWorld.Building_Storage"))]);
            if (type.Name == "RitualRoleAssignments") return Make(M("Persistent.MpRitualAssignments"));
            if (type.Name == "PsychicRitualRoleAssignments") return Make(M("Persistent.MpPsychicRitualAssignments"));
            if (type.Name == "IStorageGroupMember" || type.Name == "IStoreSettingsParent") return Make(G("RimWorld.Building_Storage"));
            if (type.Name == "IPlantToGrowSettable") return Make(G("RimWorld.Building_PlantGrower"));
            if (type.Name == "Verb") return Make(G("Verse.Verb_Shoot"));
            if (type.Name == "ISlotGroup") return Make(G("RimWorld.StorageGroup"));
            if (type.Name == "Bill") return Make(G("RimWorld.Bill_Production"));
            if (type.IsAbstract || type.IsInterface)
            {
                var concrete = game.GetTypes().FirstOrDefault(t => !t.IsAbstract && !t.ContainsGenericParameters && type.IsAssignableFrom(t));
                return concrete == null ? null : Make(concrete);
            }
            var value = objects[type] = RuntimeHelpers.GetUninitializedObject(type);
            void Link(string name, object target) => Set(value, name, target);
            void Bind(string name) => Link(name, Make(AccessTools.Field(type, name).FieldType));
            if (thingType.IsAssignableFrom(type))
            {
                Link("factionInt", own);
                Link("mapIndexOrState", (sbyte)0);
            }
            if (G("Verse.Zone").IsAssignableFrom(type)) Link("zoneManager", zones);
            if (compType.IsAssignableFrom(type)) Link("parent", Make(G("Verse.Building")));
            if (assignmentType.IsAssignableFrom(type))
            {
                if (G("RimWorld.CompAssignableToPawn_Bed").IsAssignableFrom(type)) Link("parent", Make(G("RimWorld.Building_Bed")));
                Bind("assignedPawns");
                ((IList)Get(value, "assignedPawns")).Add(pawn);
            }
            if (G("RimWorld.Bill").IsAssignableFrom(type)) Bind("billStack");
            if (G("Verse.Verb").IsAssignableFrom(type)) Link("caster", pawn);
            if (G("RimWorld.RoyalTitlePermitWorker_Targeted").IsAssignableFrom(type)) Link("caller", pawn);
            if (G("RimWorld.AbilityComp").IsAssignableFrom(type)) Bind("parent");
            if (AccessTools.Field(type, "pawn")?.FieldType == pawnType) Link("pawn", pawn);
            if (type.IsDefined(typeof(CompilerGeneratedAttribute), false))
                foreach (var field in AccessTools.GetDeclaredFields(type).Where(f => !f.IsStatic))
                    if (field.Name == "<>4__this" || field.Name.StartsWith("CS$<>8__locals") ||
                        field.FieldType == pawnType || field.FieldType == caravan.GetType() ||
                        field.Name is "bedsToAffect" or "bandNodes" ||
                        field.FieldType.Name is "MechanitorControlGroup" or "IStorageGroupMember")
                    {
                        if (field.Name == "caller" && type.DeclaringType?.Name == "RoyalTitlePermitWorker_CallShuttle")
                            Link(field.Name, traveler);
                        else Bind(field.Name);
                    }
            switch (type.Name)
            {
                case "Building_Bed":
                    Link("def", def);
                    Bind("comps");
                    ((IList)Get(value, "comps")).Add(Make(G("RimWorld.CompAssignableToPawn_Bed")));
                    break;
                case "Xenogerm": Link("targetPawn", pawn); break;
                case "HumanEmbryo": Link("implantTarget", pawn); break;
                case "HumanOvum": Link("fertilizingMan", pawn); break;
                case "Caravan_PathFollower": Link("caravan", caravan); break;
                case "OutfitForcedHandler": Bind("forcedAps"); break;
                case "ActivityGizmo": Link("thing", pawn); break;
                case "MechCarrierGizmo": Bind("carrier"); break;
                case "GeneGizmo_Resource": Bind("gene"); break;
                case "MechanitorControlGroup": Bind("tracker"); break;
                case "Command_LoadToTransporter": Bind("transComp"); break;
                case "Command_SetPlantToGrow": Bind("settable"); break;
                case "Command_SetTargetFuelLevel": Bind("refuelable"); break;
                case "StorageGroup":
                    Bind("members");
                    ((IList)Get(value, "members")).Add(Make(G("RimWorld.Building_Storage")));
                    break;
                case "StorageSettings": Bind("owner"); break;
                case "Dialog_CreateXenogerm": Bind("geneAssembler"); break;
                case "Dialog_RenameBuildingStorage_CreateNew": Bind("building"); break;
                case "BillStack": Link("billGiver", Make(G("RimWorld.Building_WorkTable"))); break;
                case "Lord": Link("faction", own); break;
                case "LordJob_Ritual": Bind("lord"); break;
                case "LordJob_BestowingCeremony":
                case "LordToil_BestowingCeremony_Wait": Link("target", pawn); break;
                case "Command_BestowerCeremony": Link("forPawn", pawn); break;
                case "PawnRitualRoleSelectionWidget": Bind("ritualAssignments"); break;
                case "PawnPsychicRitualRoleSelectionWidget": Bind("psychicRitualAssignments"); break;
                case "Dialog_BeginRitual": Bind("assignments"); break;
                case "GrowthMomentSession": Bind("letter"); break;
                case "MapPortalSession": Link("owner", own); Bind("portal"); break;
                case "RitualSession":
                case "PsychicRitualSession": Link("owner", own); break;
                case "MpRitualAssignments":
                case "MpPsychicRitualAssignments": Bind("session"); break;
                case "MpTradeSession": Link("playerNegotiator", pawn); Link("owner", own); break;
                case "MpTransferableReference": Link("session", Make(M("CaravanFormingSession"))); break;
                case "CaravanSplittingSession": Link("caravan", caravan); Link("owner", own); break;
                case "TransporterLoading":
                    Link("faction", own);
                    Bind("transporters");
                    ((IList)Get(value, "transporters")).Add(Make(G("RimWorld.CompTransporter")));
                    break;
                case "CaravanFormingSession": Link("faction", own); break;
            }
            return value;
        }

        void ConnectBank(IList packs)
        {
            void Attach(object building, object comp)
            {
                var components = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(compType));
                components.Add(comp);
                Set(building, "comps", components);
                Set(comp, "parent", building);
            }
            var facility = Make(G("Verse.Building"));
            var linked = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(thingType));
            linked.Add(facility);
            facilities = linked;
            var bank = Make(G("RimWorld.CompGenepackContainer"));
            Attach(facility, bank);
            var contents = Activator.CreateInstance(G("Verse.ThingOwner`1").MakeGenericType(thingType), [bank]);
            Set(bank, "innerContainer", contents);
            Set(bank, "tmpGenepacks", Activator.CreateInstance(packs.GetType()));
            var pack = Make(G("RimWorld.Genepack"));
            var genes = Activator.CreateInstance(G("RimWorld.GeneSet"));
            ((IList)Get(genes, "genes")).Add(Make(G("Verse.GeneDef")));
            Set(pack, "geneSet", genes);
            ((IList)Get(contents, "innerList")).Add(pack);
            Set(pack, "holdingOwner", contents);
            packs.Add(pack);
        }

        // The native selector, facility links and bed eligibility depend on a running game.
        selection = RuntimeHelpers.GetUninitializedObject(G("RimWorld.Selector"));
        var selected = new List<object>();
        Set(selection, "selected", selected);
        var selectorGetter = AccessTools.PropertyGetter(G("Verse.Find"), "Selector");
        var eligibility = new[] { "CompAssignableToPawn_Bed", "CompAssignableToPawn_DeathrestCasket" }
            .Select(name => AccessTools.Method(G("RimWorld." + name), "CanAssignTo")).ToArray();
        var facilitiesGetter = AccessTools.PropertyGetter(G("RimWorld.Building_GeneAssembler"), "ConnectedFacilities");
        foreach (var getter in new[] { selectorGetter, facilitiesGetter })
            harmony.Patch(getter, transpiler: new HarmonyMethod(typeof(OwnedCommands), nameof(Fixture)));
        foreach (var check in eligibility)
            harmony.Patch(check, transpiler: new HarmonyMethod(typeof(OwnedCommands), nameof(Eligible)));

        var ideology = AccessTools.Method(G("RimWorld.CompAssignableToPawn_Bed"), "IdeoligionForbids");
        harmony.Patch(ideology, prefix: new HarmonyMethod(typeof(OwnedCommands), nameof(Ideology)));
        var members = (IList)AccessTools.Field(G("RimWorld.StorageGroupUtility"), "tmpMembers").GetValue(null);
        var storage = Make(G("RimWorld.Building_Storage"));
        var previousActor = actor.GetValue(null);
        var covered = new HashSet<Type>();
        var failures = new List<string>();
        int count = 0;
        residents.Add(Get(own, "loadID"), data);
        try
        {
            actor.SetValue(null, own);
            Set(map, "lordManager", lords);
            Set(map, "listerBuildings", Activator.CreateInstance(G("Verse.ListerBuildings")));
            members.Add(storage);
            var foreign = RuntimeHelpers.GetUninitializedObject(G("Verse.Building"));
            Set(foreign, "factionInt", rival);
            if ((bool)fieldRule.Invoke(null, [foreign, "building"]))
                throw new Exception("Own command coverage requires active colony ownership");
            var acceptance = AccessTools.Method(M("Factions.OwnedDesignations"), "Prefix");
            var order = AccessTools.Method(M("Factions.OwnedDesignationOrders"), "Prefix");
            var manager = Make(G("Verse.DesignationManager"));
            var add = AccessTools.Method(manager.GetType(), "AddDesignation");
            var designation = RuntimeHelpers.GetUninitializedObject(G("Verse.Designation"));
            var stove = RuntimeHelpers.GetUninitializedObject(G("Verse.Building"));
            var stoveDef = RuntimeHelpers.GetUninitializedObject(G("Verse.ThingDef"));
            Set(stoveDef, "category", Enum.Parse(G("Verse.ThingCategory"), "Building"));
            Set(stove, "def", stoveDef);
            Set(designation, "target", Activator.CreateInstance(G("Verse.LocalTargetInfo"), [stove]));
            var flick = RuntimeHelpers.GetUninitializedObject(G("RimWorld.CompFlickable"));
            Set(flick, "parent", stove);
            foreach (var faction in new[] { own, rival, null })
            {
                Set(stove, "factionInt", faction);
                bool allowed = faction != rival;
                if ((bool)acceptance.Invoke(null, [stove, null]) != allowed ||
                    (bool)order.Invoke(null, [stove]) != allowed ||
                    (bool)methodRule.Invoke(null, [add, manager, new[] { designation }, false]) != allowed ||
                    (bool)fieldRule.Invoke(null, [flick, "wantSwitchOn"]) != allowed)
                    throw new Exception("Designation or flick ownership mismatch after stove ownership changed");
            }
            var assignment = Make(G("RimWorld.CompAssignableToPawn_Bed"));
            var assign = AccessTools.Method(assignment.GetType(), "TryAssignPawn");
            var occupants = (IList)Get(assignment, "assignedPawns");
            var props = RuntimeHelpers.GetUninitializedObject(G("RimWorld.CompProperties_AssignableToPawn"));
            Set(props, "maxAssignedPawnsCount", 2);
            Set(assignment, "props", props);
            occupants.Clear();
            bool CanAssign() => (bool)methodRule.Invoke(null, [assign, assignment, new[] { pawn }, false]);
            if (!CanAssign()) throw new Exception("Could not assign an empty double bed");
            occupants.Add(traveler);
            incompatible = true;
            if (CanAssign()) throw new Exception("Bed command ignored a new ideology conflict");
            incompatible = false;
            if (!CanAssign()) throw new Exception("Compatible double bed assignment denied");
            occupants.Clear();
            occupants.Add(pawn);
            Console.WriteLine("ALLIES bed assignment rechecks ideology after another assignment");
            foreach (var handler in handlers.Cast<object>())
            {
                if ((bool)Get(handler, "debugOnly") || (bool)Get(handler, "hostOnly")) continue;
                var type = (Type)Get(handler, "targetType");
                var method = handler.GetType().Name == "SyncField" ? null : (MethodInfo)Get(handler, "method");
                var name = method?.Name ?? (string)Get(handler, "memberPath");
                // ColonyChecks exercises this with a registered ideology and a separate reform draft.
                if (method?.DeclaringType == G("RimWorld.IdeoDevelopmentUtility") && name == "ApplyChangesToIdeo") continue;
                try
                {
                    var target = type == null ? null : type == pawnType && name.Contains("/guest/") ? prisoner : Make(type);
                    if (target == null && type != null) throw new Exception("missing receiver");
                    bool allowed;
                    if (method == null) allowed = (bool)fieldRule.Invoke(null, [target, name]);
                    else
                    {
                        var args = method.GetParameters().Select(p =>
                        {
                            var t = p.ParameterType;
                            if (t.IsByRef || t.IsPointer || typeof(Delegate).IsAssignableFrom(t)) return null;
                            return Make(t);
                        }).ToArray();
                        if (type?.Name == "Building_GeneAssembler" && name == "Start") ConnectBank((IList)args[0]);
                        var context = (Enum)Get(handler, "context");
                        bool mapSelected = context.HasFlag((Enum)Enum.Parse(context.GetType(), "MapSelected"));
                        if (mapSelected)
                        {
                            selected.Clear();
                            var parent = method.DeclaringType.DeclaringType ?? method.DeclaringType;
                            if (parent.Name == "ITab_Bills")
                            {
                                var table = Make(G("RimWorld.Building_WorkTable"));
                                Set(table, "billStack", Make(G("RimWorld.BillStack")));
                                selected.Add(table);
                            }
                            else if (parent.Name == "ITab_Pawn_Visitor") selected.Add(prisoner);
                            else selected.Add(thingType.IsInstanceOfType(target) ? target : pawn);
                        }
                        allowed = (bool)methodRule.Invoke(null, [method, target, args, mapSelected]);
                    }
                    if (!allowed) throw new Exception("denied");
                    count++;
                    if (type != null || method != null) covered.Add(type ?? method.DeclaringType);
                }
                catch (Exception e) { failures.Add($"{(type ?? method?.DeclaringType)?.FullName}.{name}: {e}"); }
            }
        }
        finally
        {
            incompatible = false;
            harmony.Unpatch(ideology, HarmonyPatchType.Prefix, harmony.Id);
            members.Remove(storage);
            Set(map, "lordManager", previousLords);
            Set(map, "listerBuildings", previousBuildings);
            residents.Remove(Get(own, "loadID"));
            AccessTools.Method(comp.GetType(), "InvalidateResidents").Invoke(comp, null);
            actor.SetValue(null, previousActor);
            foreach (var check in eligibility.Append(selectorGetter).Append(facilitiesGetter))
                harmony.Unpatch(check, HarmonyPatchType.Transpiler, harmony.Id);
            selection = facilities = null;
        }
        foreach (var error in failures) Console.WriteLine("DENIED " + error);
        Console.WriteLine($"COMMAND {count} ordinary actions across {covered.Count} receiver or static declaring types");
        if (failures.Count != 0 || count == 0) throw new Exception("Own command coverage: " + failures.Count + " failures");
    }
}
