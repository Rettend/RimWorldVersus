using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class NiceBillExpansion
{
    private static MethodInfo scope, changed, refresh;
    private static readonly ConditionalWeakTable<Game, HashSet<string>> hidden = new();
    private static HashSet<string> Recipes => hidden.GetOrCreateValue(Current.Game);

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "NiceBillTabExpansion.";
        const string store = root + "Storage.HiddenRecipeStore";
        var plan = new ModPatches(assembly, typeof(NiceBillExpansion));
        scope = plan.Method(store, "get_CurrentScope", "static HideScope()");
        changed = plan.Method(root + "NiceBillTab.HiddenRecipeViewMode", "HandleHiddenStateChanged", "static Void(Building_WorkTable)");
        refresh = plan.Method(store, "RefreshNiceBillTab", "static Void()");
        plan.Add(store, "SetHidden", "static Void(Building_WorkTable,RecipeDef,Boolean)", nameof(Set));
        plan.Add(store, "IsHidden", "static Boolean(Building_WorkTable,RecipeDef)", nameof(IsHidden));
        plan.Add(store, "AnyHidden", "static Boolean(Building_WorkTable)", nameof(Any));
        plan.Add(root + "NiceBillTabExpansionGameComponent", "ExposeData", "Void()", postfix: nameof(Expose));
        return plan;
    }

    private static void Expose()
    {
        if (Multiplayer.Client == null) return;
        var entries = Scribe.mode == LoadSaveMode.Saving ? Recipes.OrderBy(x => x, System.StringComparer.Ordinal).ToList() : null;
        Scribe_Collections.Look(ref entries, "versusHiddenRecipes", LookMode.Value);
        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            Recipes.Clear();
            if (entries != null) Recipes.UnionWith(entries);
        }
    }

    private static int Scope => (int)scope.Invoke(null, null);
    private static string Key(Building_WorkTable bench, int mode, RecipeDef recipe) =>
        bench.Faction.loadID + ":" + (mode == 0 ? bench.thingIDNumber.ToString() : mode == 1 ? bench.def.defName : "*") + ":" + recipe.defName;

    private static bool IsHidden(Building_WorkTable __0, RecipeDef __1, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = NiceBills.Own(__0, Multiplayer.RealPlayerFaction) && __1 != null && Recipes.Contains(Key(__0, Scope, __1));
        return false;
    }

    private static bool Any(Building_WorkTable __0, ref bool __result)
    {
        if (Multiplayer.Client == null) return true;
        var mode = Scope;
        __result = NiceBills.Own(__0, Multiplayer.RealPlayerFaction) && __0.def.AllRecipes.Any(r => Recipes.Contains(Key(__0, mode, r)));
        return false;
    }

    private static bool Set(Building_WorkTable __0, RecipeDef __1, bool __2)
    {
        if (Multiplayer.Client == null) return true;
        if (Multiplayer.ShouldSync && NiceBills.Own(__0, Multiplayer.RealPlayerFaction)) Hide(__0, __1, Scope, __2);
        return false;
    }

    [SyncMethod(cancelIfAnyArgNull = true)]
    private static void Hide(Building_WorkTable bench, RecipeDef recipe, int mode, bool hide)
    {
        if (scope == null || !NiceBills.Own(bench, TickPatch.currentExecutingCmdFaction) ||
            mode is < 0 or > 2 || !bench.def.AllRecipes.Contains(recipe)) return;
        var key = Key(bench, mode, recipe);
        if (hide) Recipes.Add(key);
        else Recipes.Remove(key);
        if (!NiceBills.Own(bench, Multiplayer.RealPlayerFaction)) return;
        changed.Invoke(null, [bench]);
        refresh.Invoke(null, null);
    }
}
