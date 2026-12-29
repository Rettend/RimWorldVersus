using HarmonyLib;
using RimWorld;
using RimWorldVersus;
using UnityEngine;
using Verse;
using Mp = Multiplayer.Client.Multiplayer;

// Exercise the linked production code through actual Harmony UI boundaries,
// then click the stored menu callbacks after the drawing context has unwound.
var harmony = new Harmony("Multiplayer.Tests.BillOwnership");
harmony.PatchAll(typeof(BillOwnership).Assembly);
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    checks++;
}

var owner = new Faction();
var enemy = new Faction();
var original = new Building_WorkTable { Faction = owner };
var selected = new Building_WorkTable { Faction = owner };
var foreign = new Building_WorkTable { Faction = enemy };
var bill = new Bill_Production { billStack = new BillStack { billGiver = original } };
var tab = new ITab_Bills();
var config = new Dialog_BillConfig(bill);
var windows = new WindowStack();
Action empty = static () => { };
int edits = 0;
Action edit = () => edits++;
Mp.RealPlayerFaction = owner;
Find.Selector.SingleSelectedThing = original;

FloatMenu Menu(Action action) => new([new FloatMenuOption(action)]);
FloatMenu TabMenu(Building building, Action action)
{
    Find.Selector.SingleSelectedThing = building;
    var menu = Menu(action);
    tab.Draw = () => windows.Add(menu);
    tab.FillTab();
    tab.Draw = empty;
    return menu;
}
FloatMenu ConfigMenu(Action action)
{
    var menu = Menu(action);
    config.Draw = () => windows.Add(menu);
    config.DoWindowContents(default);
    config.Draw = empty;
    return menu;
}
void Rejected(FloatMenu menu, string name)
{
    int before = edits;
    int rejected = Messages.Rejections;
    menu[0].action();
    Check(edits == before && Messages.Rejections == rejected + 1, name);
}
void Allowed(FloatMenu menu, string name)
{
    int before = edits;
    int rejected = Messages.Rejections;
    menu[0].action();
    Check(edits == before + 1 && Messages.Rejections == rejected, name);
}

Multiplayer.Client.Factions.BuildingAccess.Ally = enemy;
var shared = TabMenu(foreign, edit);
Allowed(shared, "An allied bench can receive a new bill.");
Multiplayer.Client.Factions.BuildingAccess.Ally = null;
Rejected(shared, "The same open menu stops working when the alliance ends.");
Find.Selector.SingleSelectedThing = original;

// Inactive paths must leave ordinary drawing and callbacks untouched.
Mp.session = null;
var inactive = TabMenu(foreign, edit);
Check(ReferenceEquals(inactive[0].action, edit), "Single-player menus must not be wrapped.");
Allowed(inactive, "Single-player bill callbacks stay native.");
Mp.session = new object();
Mp.InInterface = false;
inactive = TabMenu(foreign, edit);
Check(ReferenceEquals(inactive[0].action, edit), "Simulation-context menus must not be wrapped.");
Mp.InInterface = true;
Mp.GameComp.multifaction = false;
inactive = ConfigMenu(edit);
Check(ReferenceEquals(inactive[0].action, edit), "Same-faction multiplayer config menus stay native.");
Mp.GameComp.multifaction = true;

// Reject before drawing, since native bill drawing can itself mutate a bill.
int drawn = 0;
tab.Draw = () => drawn++;
Find.Selector.SingleSelectedThing = foreign;
Text.Font = GameFont.Medium;
Text.Anchor = TextAnchor.MiddleCenter;
tab.FillTab();
Check(drawn == 0 && Widgets.Labels > 0, "Foreign bill tabs must not execute native drawing.");
Check(Text.Font == GameFont.Medium && Text.Anchor == TextAnchor.MiddleCenter,
    "Read-only drawing must restore the caller's text settings.");
original.Faction = enemy;
config.Draw = () => drawn++;
config.DoWindowContents(default);
Check(drawn == 0, "Foreign bill config must not execute native drawing.");
original.Faction = owner;
tab.Draw = config.Draw = empty;

var tabMenu = TabMenu(original, edit);
Allowed(tabMenu, "Owned bill tab callbacks remain editable after drawing ends.");
Find.Selector.SingleSelectedThing = foreign;
Rejected(tabMenu, "A stale Add bill menu cannot target a newly selected enemy bench.");
Find.Selector.SingleSelectedThing = null;
Rejected(tabMenu, "A stale tab menu cannot act after selection is cleared.");
Find.Selector.SingleSelectedThing = new Building { Faction = owner };
Rejected(tabMenu, "Tab callbacks require a current worktable, not merely an owned building.");
Find.Selector.SingleSelectedThing = selected;
original.Faction = enemy;
Rejected(tabMenu, "Selecting an owned bench must not authorize the original now-foreign bill source.");
original.Faction = owner;
Allowed(tabMenu, "Changing to another owned worktable remains allowed.");
Mp.RealPlayerFaction = enemy;
Rejected(tabMenu, "Open tab menus recheck the local faction at click time.");
Mp.RealPlayerFaction = owner;

var configMenu = ConfigMenu(edit);
Find.Selector.SingleSelectedThing = foreign;
Allowed(configMenu, "Config callbacks use their original bill, not the unrelated selection.");
bill.billStack.billGiver = foreign;
Rejected(configMenu, "Config callbacks must resolve the original bill's current giver.");
bill.billStack.billGiver = null;
Rejected(configMenu, "Config callbacks must reject a detached bill giver.");
bill.billStack = null;
Rejected(configMenu, "Config callbacks must reject a removed bill stack.");
bill.billStack = new BillStack { billGiver = selected };
Allowed(configMenu, "Moving the original bill to another owned giver remains allowed.");
Mp.RealPlayerFaction = enemy;
Rejected(configMenu, "Open config menus recheck the local faction at click time.");
Mp.RealPlayerFaction = owner;
bill.billStack.billGiver = original;

// A second config draw must not replace the bill retained by an older menu.
var secondBill = new Bill_Production { billStack = new BillStack { billGiver = selected } };
var secondConfig = new Dialog_BillConfig(secondBill);
secondConfig.DoWindowContents(default);
original.Faction = enemy;
Rejected(configMenu, "A later config draw cannot retarget an older menu to a different bill.");
original.Faction = owner;

// Nested storage-group menus inherit the callback's source, even on later frames.
FloatMenu nested = null;
var parent = TabMenu(original, () =>
{
    nested = Menu(edit);
    windows.Add(nested);
});
parent[0].action();
Check(nested != null, "An authorized parent menu must execute its submenu callback.");
Find.Selector.SingleSelectedThing = foreign;
Rejected(nested, "Nested tab menus retain the current-selection permission check.");
Find.Selector.SingleSelectedThing = selected;
original.Faction = enemy;
Rejected(nested, "Nested tab menus retain the original-building permission check.");
original.Faction = owner;
var configParent = ConfigMenu(() =>
{
    nested = Menu(edit);
    windows.Add(nested);
});
configParent[0].action();
bill.billStack.billGiver = foreign;
Rejected(nested, "Nested config menus retain the original bill and resolve its current giver.");
bill.billStack.billGiver = original;

// Reusing an option must not double-wrap it or replace its original source.
tabMenu = TabMenu(original, edit);
Action wrapped = tabMenu[0].action;
config.Draw = () => windows.Add(tabMenu);
config.DoWindowContents(default);
config.Draw = empty;
Check(ReferenceEquals(wrapped, tabMenu[0].action), "An existing guarded option must not be wrapped again.");
Find.Selector.SingleSelectedThing = foreign;
Rejected(tabMenu, "Reusing a tab menu in config must not weaken its original selection guard.");

// Exceptions must preserve their identity and restore the enclosing context.
var failure = new InvalidOperationException("Expected UI failure");
void Throws(Action draw, string name)
{
    try { draw(); }
    catch (Exception exception)
    {
        Check(ReferenceEquals(exception, failure), name);
        return;
    }
    throw new Exception(name + ": exception was swallowed.");
}
void UnrelatedMenu(string name)
{
    var unrelated = Menu(edit);
    windows.Add(unrelated);
    Check(ReferenceEquals(unrelated[0].action, edit) && !BillOwnershipMenus.Current.HasSource, name);
}
Find.Selector.SingleSelectedThing = original;
tab.Draw = () => throw failure;
Throws(tab.FillTab, "Tab drawing must propagate the original exception.");
UnrelatedMenu("A throwing tab draw must not leak its context into unrelated menus.");
tab.Draw = empty;
config.Draw = () => throw failure;
Throws(() => config.DoWindowContents(default), "Config drawing must propagate the original exception.");
UnrelatedMenu("A throwing config draw must not leak its context into unrelated menus.");
config.Draw = empty;
var throwing = TabMenu(original, () => throw failure);
Throws(throwing[0].action, "Guarded callbacks must propagate the original exception.");
UnrelatedMenu("A throwing callback must not leak its context into unrelated menus.");

config.Draw = () =>
{
    Throws(throwing[0].action, "A nested callback preserves its exception.");
    nested = Menu(edit);
    windows.Add(nested);
};
config.DoWindowContents(default);
config.Draw = empty;
Find.Selector.SingleSelectedThing = foreign;
Allowed(nested, "A throwing callback must restore the enclosing config, not its tab selection guard.");
original.Faction = enemy;
Rejected(nested, "Restoring the enclosing config must retain its original-bill ownership guard.");
original.Faction = owner;
Find.Selector.SingleSelectedThing = original;

// A nested drawing failure restores the outer source, rather than clearing it.
tab.Draw = () =>
{
    config.Draw = () => throw failure;
    Throws(() => config.DoWindowContents(default), "Nested config drawing preserves its exception.");
    nested = Menu(edit);
    windows.Add(nested);
};
tab.FillTab();
tab.Draw = config.Draw = empty;
Find.Selector.SingleSelectedThing = foreign;
Rejected(nested, "A nested config exception must restore the outer tab's selection guard.");
UnrelatedMenu("The outer finalizer must restore the context after nested drawing.");

// Existing menu actions stay native if multiplayer restrictions are inactive.
Mp.session = null;
Allowed(tabMenu, "A previously guarded menu must not restrict single-player callbacks.");
Mp.session = new object();

// Medical/non-building givers are intentionally outside the ownership filter.
var medical = new Dialog_BillConfig(new Bill_Production { billStack = new BillStack { billGiver = new object() } });
var medicalMenu = Menu(edit);
medical.Draw = () => windows.Add(medicalMenu);
medical.DoWindowContents(default);
Check(ReferenceEquals(medicalMenu[0].action, edit), "Non-building bill giver menus remain outside this guard.");

// The rename boundary is unchanged and still closes only stale bill renames.
var rename = new Dialog_RenameBill(bill);
original.Faction = enemy;
rename.WindowOnGUI();
Check(rename.Closed && rename.Draws == 0, "Stale foreign bill rename windows must close before drawing.");
original.Faction = owner;
var ordinary = new Window();
ordinary.WindowOnGUI();
Check(ordinary.Draws == 1, "Unrelated windows must retain native drawing.");

// Use real patched calls in the allocation check, not a mirror of the prefix.
void NoDrawAllocations(Action draw, string name)
{
    for (int i = 0; i < 10_000; i++) draw();
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 10_000; i++) draw();
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Check(allocated == 0, $"{name}: allocated {allocated} bytes.");
}
Find.Selector.SingleSelectedThing = original;
NoDrawAllocations(tab.FillTab, "Active tab drawing without a menu must not allocate");
NoDrawAllocations(() => config.DoWindowContents(default), "Active config drawing without a menu must not allocate");
Mp.session = null;
NoDrawAllocations(tab.FillTab, "Inactive tab drawing must not allocate");
NoDrawAllocations(() => config.DoWindowContents(default), "Inactive config drawing must not allocate");
Console.WriteLine($"Passed {checks} bill ownership checks (real Harmony, managed UI fixtures, not a live game).");
