using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using MpClient = Multiplayer.Client.Multiplayer;

namespace RimWorldVersus
{
    // These checks deliberately apply only in the local interface. Never use the
    // local player's faction to filter a synchronized command or simulation tick.
    internal static class BillOwnership
    {
        internal static string OwnerOnlyLabel => "MpVersusBillOwnerOnly".Translate();

        internal static bool Active =>
            MpClient.session != null && MpClient.InInterface && MpClient.GameComp?.multifaction == true;

        internal static bool IsReadOnly(Building building) =>
            Active && building != null && building.Faction != MpClient.RealPlayerFaction;

        internal static void DrawReadOnly(Rect rect)
        {
            GameFont font = Text.Font;
            TextAnchor anchor = Text.Anchor;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.Label(rect, OwnerOnlyLabel);
            Text.Font = font;
            Text.Anchor = anchor;
        }

        internal static void RejectEdit()
        {
            Messages.Message(OwnerOnlyLabel, MessageTypeDefOf.RejectInput, historical: false);
        }
    }

    // A menu can outlive the frame that created it. Recheck its source when the
    // player clicks, including nested storage-group menus and selection changes
    // while an Add bill menu is open. This wraps local UI callbacks, not MP's
    // registered methods/delegates; their normal synchronization stays intact.
    internal static class BillOwnershipMenus
    {
        [ThreadStatic]
        internal static Func<bool> CanEdit;

        private static readonly AccessTools.FieldRef<FloatMenu, List<FloatMenuOption>> Options =
            AccessTools.FieldRefAccess<FloatMenu, List<FloatMenuOption>>("options");

        private static readonly ConditionalWeakTable<FloatMenuOption, object> GuardedOptions =
            new ConditionalWeakTable<FloatMenuOption, object>();

        internal static void Guard(FloatMenu menu)
        {
            Func<bool> canEdit = CanEdit;
            if (canEdit == null || !BillOwnership.Active)
                return;

            foreach (FloatMenuOption option in Options(menu))
            {
                if (option.action == null || GuardedOptions.TryGetValue(option, out _))
                    continue;

                Action action = option.action;
                option.action = () =>
                {
                    if (BillOwnership.Active && !canEdit())
                    {
                        BillOwnership.RejectEdit();
                        return;
                    }

                    Func<bool> previous = CanEdit;
                    CanEdit = canEdit;
                    try
                    {
                        action();
                    }
                    finally
                    {
                        CanEdit = previous;
                    }
                };
                GuardedOptions.Add(option, new object());
            }
        }
    }

    // FillTab contains both clipboard paste and the complete bill listing:
    // add/delete/reorder/copy/suspend, repeat mode/count, unpause, and Details.
    // Do not merely disable GUI controls: drawing a bill can itself write fields.
    [HarmonyPatch(typeof(ITab_Bills), "FillTab")]
    internal static class BillOwnershipTabPatch
    {
        private static bool Prefix(out Func<bool> __state)
        {
            __state = BillOwnershipMenus.CanEdit;
            if (!BillOwnership.Active)
                return true;

            Building building = Find.Selector.SingleSelectedThing as Building;
            if (BillOwnership.IsReadOnly(building))
            {
                BillOwnership.DrawReadOnly(new Rect(10f, 10f, 400f, 80f));
                return false;
            }

            // Per-bill menus capture the original bill; Add bill instead resolves
            // SelTable at click time. Both the original and current selection
            // must remain editable, so neither kind can target an enemy bench.
            BillOwnershipMenus.CanEdit = () =>
            {
                Building_WorkTable selected = Find.Selector.SingleSelectedThing as Building_WorkTable;
                return !BillOwnership.IsReadOnly(building) && selected != null &&
                    !BillOwnership.IsReadOnly(selected);
            };
            return true;
        }

        private static Exception Finalizer(Exception __exception, Func<bool> __state)
        {
            BillOwnershipMenus.CanEdit = __state;
            return __exception;
        }
    }

    // Also protects dialogs left open during a faction/ownership change. The
    // Biotech mech bill dialog inherits this method, so its pane is covered too.
    [HarmonyPatch(typeof(Dialog_BillConfig), nameof(Dialog_BillConfig.DoWindowContents))]
    internal static class BillOwnershipConfigPatch
    {
        private static bool Prefix(Rect inRect, Bill_Production ___bill, out Func<bool> __state)
        {
            __state = BillOwnershipMenus.CanEdit;
            if (!BillOwnership.Active)
                return true;

            if (BillOwnership.IsReadOnly(___bill.billStack?.billGiver as Building))
            {
                BillOwnership.DrawReadOnly(inRect);
                return false;
            }

            // Medical bills and non-building bill givers are outside this fix.
            if (___bill.billStack?.billGiver is Building)
            {
                BillOwnershipMenus.CanEdit = () =>
                {
                    Building building = ___bill.billStack?.billGiver as Building;
                    return building != null && !BillOwnership.IsReadOnly(building);
                };
            }
            return true;
        }

        private static Exception Finalizer(Exception __exception, Func<bool> __state)
        {
            BillOwnershipMenus.CanEdit = __state;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
    internal static class BillOwnershipMenuPatch
    {
        private static void Prefix(Window window)
        {
            // No other menus are touched: CanEdit exists only while drawing the
            // bill UI or invoking one of its guarded local menu callbacks.
            if (window is FloatMenu menu)
                BillOwnershipMenus.Guard(menu);
        }
    }

    // Rename uses a shared generic Dialog_Rename<T> implementation. Patching
    // that generic method risks affecting unrelated rename dialogs on Mono.
    // Instead, close only a stale bill-rename window at its UI drawing boundary.
    [HarmonyPatch(typeof(Window), nameof(Window.WindowOnGUI))]
    internal static class BillOwnershipRenamePatch
    {
        private static readonly FieldInfo Renaming =
            AccessTools.Field(typeof(Dialog_Rename<Bill_Production>), "renaming");

        private static bool Prefix(Window __instance)
        {
            if (!(__instance is Dialog_RenameBill) || !BillOwnership.Active)
                return true;

            Bill_Production bill = (Bill_Production)Renaming.GetValue(__instance);
            if (!BillOwnership.IsReadOnly(bill?.billStack?.billGiver as Building))
                return true;

            __instance.Close(doCloseSound: false);
            BillOwnership.RejectEdit();
            return false;
        }
    }
}
