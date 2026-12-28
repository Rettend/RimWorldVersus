using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static partial class MintMenus
{
    private static Assembly mint;

    internal static ModPatches Resolve(Assembly assembly)
    {
        // A new window or shortcut can add a writer without changing any existing signature.
        var id = assembly.ManifestModule.ModuleVersionId;
        bool hasSelectHook = id == new Guid("f98d42ca-ae71-4586-b602-bf5df323a5ba");
        if (!hasSelectHook && id != new Guid("993a3457-9579-40f1-86e9-eb4ba8450f42"))
            throw new InvalidOperationException("Unreviewed Mint Menus build; check its menu actions before enabling multiplayer.");
        mint = assembly;
        const string root = "DubsMintMenus.";
        const string hooks = root + "HarmonyPatches+";
        const string bills = root + "Patch_BillStack_DoListing";
        const string health = root + "Patch_HealthCardUtility";
        const string plants = root + "Dialog_FancyDanPlantSetterBob";
        const string queue = root + "MainTabWindow_MintResearch+MysterBox";
        var plan = new ModPatches(assembly, typeof(MintMenus));
        void Block(string type, string method, string signature) =>
            plan.Add(type, method, signature, prefix: nameof(SinglePlayer));

        plan.Add(bills, "Prefix", "static Void(Rect&)", prefix: nameof(Table));
        plan.Add(bills, "Dobills", "static Void(Rect,HashSet`1,List`1)",
            reads: [plan.Filter(bills, "billtab", 1, nameof(Recipes))]);
        plan.Add(bills, "DoRow", "static Void(RecipeDef,HashSet`1,Precept_Building)", prefix: nameof(OneTable));
        Block(bills, "Drawtab", "static Void(Rect,Int32,String)");
        Block(bills, "DoClones", "static Void(Rect,HashSet`1)");
        Block(bills, "MakeBenchTemplate", "static Void(IBillGiver)");
        Block(bills, "ApplyTemplateToBench", "static Void(FBenchTemplate,IBillGiver)");

        // DrawSurgeryOption invokes the game's FloatMenuOption, including its confirmations.
        plan.Add(root + "HarmonyPatches", "TabSizeAdjuster", "static Void(InspectTabBase,Rect&)", prefix: nameof(SizeTab));
        plan.Add(health, "Postfix", "static Void(Rect,Pawn,Thing)", prefix: nameof(Patient));
        plan.Method(health, "recipeOptionsMaker", "static List`1(Pawn,Thing)");
        plan.Method(health, "DrawSurgeryOption", "static Void(BillEntry,FloatMenuOption,Rect)");
        Block(health, "GenerateListing", "static Void(Pawn,RecipeDef,BodyPartRecord)");

        plan.Add(root + "Patch_Command_SetPlantToGrow", "Prefix", "static Boolean()",
            reads: [plan.Filter(root + "Settings", "ReplacePlantMenu", 1, nameof(UsePlantPicker))]);
        plan.Method(plants, "Clicked", "Void(ThingDef)");
        plan.Add(plants, "SetPlant", "static Void(IPlantToGrowSettable,ThingDef)", prefix: nameof(CanPlant));
        plan.sync = plan.targets[^1].method;

        Block(hooks + "Patch_ResearchManager", "Prefix", "static Void()");
        Block(hooks + "Patch_ResearcherShouldSkip", "Prefix", "static Void()");
        Block(hooks + "Patch_FinishProject", "Prefix", "static Void(Boolean&)");
        Block(hooks + "Patch_FinishProject", "Postfix", "static Void(ResearchProjectDef)");
        Block(hooks + "Patch_FinishProject", "Advance", "static Void()");
        Block(hooks + "Patch_FinishProject", "FillKnowledgeSlots", "static Void()");
        Block(queue, "SetTargetProject", "static Void(ResearchProjectDef,ResearchProjectDef)");
        Block(queue, "OrderQueue", "static Void(Int32,Int32)");
        Block(queue, "PushToQueue", "static Void(ResearchProjectDef)");
        Block(queue, "InsertQueue", "static Void(Int32,ResearchProjectDef)");
        Block(queue, "RemoveFromQueue", "static Void(ResearchProjectDef)");
        Block(queue, "NullOff", "static Void()");
        Block(queue, "RollQueue", "static Void()");

        Block(hooks + "Patch_MainTabsRoot", "Prefix", "static Void(MainButtonDef&)");
        Block(hooks + "Patch_MainButtonsOnGUI", "Prefix", "static Void()");
        Block(hooks + "H_GizmoGridDrawer", "Prefix", "static Void(Gizmo,GizmoResult&)");
        if (hasSelectHook)
            plan.Add(hooks + "H_DesignatorManager_Select", "Prefix", "static Boolean(Designator)", prefix: nameof(AllowOriginal));
        plan.Add(hooks + "Patch_InterfaceTryActivate", "Prefix", "static Boolean()", prefix: nameof(AllowOriginal));
        plan.Add(root + "Patch_CompAssignableToPawn", "Prefix", "static Boolean(CompAssignableToPawn&)", prefix: nameof(AllowOriginal));
        Gear(plan);
        Block(root + "Dialog_PowerManager", "SwitchOffAllOf", "Void(ThingDef)");
        plan.Add(root + "MainButtonWorker_MintBillMenu", "get_Disabled", "Boolean()", prefix: nameof(AllowOriginal));

        plan.Native(typeof(MainButtonWorker), "get_Visible", prefix: nameof(Visible));
        plan.Native(typeof(MainTabsRoot), nameof(MainTabsRoot.ToggleTab), prefix: nameof(Tab));
        plan.Native(typeof(WindowStack), nameof(WindowStack.Add), prefix: nameof(WindowAllowed));
        return plan;
    }

    private static bool SinglePlayer() => Multiplayer.Client == null;
    private static int Recipes(int tab) => SinglePlayer() ? tab : 0;
    private static bool UsePlantPicker(bool enabled) => SinglePlayer() ? enabled : !NicePlants.Active;
    internal static bool MintPlantShortcut => mint != null && UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftControl);

    private static bool AllowOriginal(ref bool __result)
    {
        if (SinglePlayer()) return true;
        __result = true;
        return false;
    }

    private static bool Tab(MainButtonDef __0) =>
        SinglePlayer() || __0?.workerClass?.Assembly != mint && __0?.tabWindowClass?.Assembly != mint;

    private static bool Visible(MainButtonWorker __instance) => Tab(__instance.def) ||
        __instance.GetType() == gearButton && __instance.def.tabWindowClass == null;

    private static bool WindowAllowed(Window __0) =>
        SinglePlayer() || __0.GetType().Assembly != mint ||
        __0.GetType().FullName is "DubsMintMenus.Dialog_FancyDanPlantSetterBob" or "DubsMintMenus.Dialog_Options"
            or GearWindow or StockPicker;

    private static bool Table() => SinglePlayer() ||
        Find.Selector.SingleSelectedThing is Building_WorkTable { Spawned: true } table && table.Faction == Faction.OfPlayer;

    private static bool OneTable(HashSet<Building> __1) => SinglePlayer() ||
        __1 is { Count: 1 } && __1.First() is Building_WorkTable { Spawned: true } table && table.Faction == Faction.OfPlayer;

    private static bool SizeTab(InspectTabBase __0) => SinglePlayer() || __0 is not ITab_Pawn_Health tab ||
        tab.PawnForHealth is { Spawned: true, Dead: false } pawn && Patient(pawn, tab.SelThing) && tab.ShouldAllowOperations();

    private static bool Patient(Pawn __1, Thing __2) => SinglePlayer() ||
        __1 is { Spawned: true, Dead: false } && __1 == __2 && Captivity.CanOperate(__1, Faction.OfPlayer);

    internal static bool CanPlant(IPlantToGrowSettable __0, ThingDef __1)
    {
        if (SinglePlayer()) return true;
        var actor = Multiplayer.InInterface ? Faction.OfPlayer : TickPatch.currentExecutingCmdFaction;
        if (!PlayerRelations.Player(actor) || __1 is not { category: ThingCategory.Plant, plant: not null }) return false;
        bool owned = __0 switch
        {
            Zone_Growing { zoneManager: { } zones } zone => zones.map?.MpComp() is { } comp &&
                comp.factionData.TryGetValue(actor.loadID, out var data) && data.zoneManager == zones &&
                zones.AllZones.Contains(zone),
            Building { Spawned: true } building => building.Faction == actor,
            _ => false
        };
        return owned && PlantUtility.CanSowOnGrower(__1, __0) && Command_SetPlantToGrow.IsPlantAvailable(__1, __0.Map);
    }
}
