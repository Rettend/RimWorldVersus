using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

public class Page_ColonyKit : Page
{
    public ColonyKitDef selected;
    public Action<ColonyKitDef> chosen;
    // Names of the players who already have this kit in the current game.
    public Func<ColonyKitDef, IEnumerable<string>> pickedBy;

    public override string PageTitle => "MpVersusChooseKit".Translate();

    public override void DoWindowContents(Rect rect)
    {
        DrawPageTitle(rect);
        DoBottomButtons(rect);
    }

    public override bool CanDoNext() => selected != null && base.CanDoNext();

    public override void DoNext()
    {
        chosen?.Invoke(selected);
        base.DoNext();
    }
}

public class ColonyKitWindow(ColonyKitDef kit) : Window
{
    public readonly ColonyKitDef kit = kit;

    public override void DoWindowContents(Rect rect) => Widgets.Label(rect, kit.LabelCap);
}

public static partial class ColonyKits
{
    public static IEnumerable<ColonyKitDef> All =>
        DefDatabase<ColonyKitDef>.AllDefsListForReading.OrderBy(kit => kit.order);
}
