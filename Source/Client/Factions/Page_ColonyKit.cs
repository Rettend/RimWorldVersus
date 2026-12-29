using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Multiplayer.Client.Factions;

[HarmonyPatch(typeof(LearningReadout), nameof(LearningReadout.LearningReadoutOnGUI))]
static class HideLearningHelperOverKits
{
    static bool Prefix() => !Find.WindowStack.IsOpen<Page_ColonyKit>() && !Find.WindowStack.IsOpen<ColonyKitWindow>();
}

public class Page_ColonyKit : Page
{
    public ColonyKitDef selected;
    public Action<ColonyKitDef> chosen;
    public Func<ColonyKitDef, IEnumerable<string>> pickedBy;

    private KitCard[] cards;
    private KitDetails details;
    private int refresh;

    public override string PageTitle => "MpVersusChooseKit".Translate();
    public override Vector2 InitialSize => new(UI.screenWidth, UI.screenHeight);

    public override void PreOpen()
    {
        preventDrawTutor = true;
        base.PreOpen();
        cards = ColonyKits.All.Select(kit => new KitCard(kit)).ToArray();
        selected ??= cards[0].kit;
        refresh = 0;
    }

    public override void WindowUpdate()
    {
        base.WindowUpdate();
        foreach (var card in cards) card.portrait.Prepare();
    }

    public override void PostClose()
    {
        foreach (var card in cards) card.portrait.Dispose();
        details = null;
        base.PostClose();
    }

    public override void DoWindowContents(Rect rect)
    {
        if (pickedBy != null && Time.frameCount >= refresh)
        {
            foreach (var card in cards) card.picks = string.Join(", ", pickedBy(card.kit) ?? Enumerable.Empty<string>());
            refresh = Time.frameCount + 30;
        }
        var e = Event.current;
        if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.LeftArrow || e.keyCode == KeyCode.RightArrow))
        {
            int index = Array.FindIndex(cards, card => card.kit == selected) + (e.keyCode == KeyCode.LeftArrow ? -1 : 1);
            selected = cards[(index + cards.Length) % cards.Length].kit;
            SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
            e.Use();
        }

        DrawPageTitle(rect);
        const float top = 38, bottom = 46;
        float gap = rect.width < 1400 ? 4 : 8;
        float slim = Mathf.Clamp(rect.width * .078f, 100, 170);
        float width = (rect.width - slim - gap * (cards.Length - 1)) / (cards.Length - 1);
        var look = new KitCard.Look(cards, width, slim, rect.height - top - bottom);

        float x = 0;
        Rect chosenCard = default;
        KitCard active = null;
        foreach (var card in cards)
        {
            var place = new Rect(x, top, card.kit.Open ? slim : width, look.height);
            x = place.xMax + gap;
            if (card.kit == selected)
            {
                chosenCard = place;
                active = card;
            }
            else if (card.Draw(place, look, false))
            {
                selected = card.kit;
                SoundDefOf.Click.PlayOneShotOnCamera();
            }
        }
        // The first click of a frame changes the selection, so the old card is still drawn as selected here.
        if (active == null) return;
        var panel = new Rect(0, chosenCard.yMax + 8, rect.width, rect.height - chosenCard.yMax - 8 - bottom);
        var accent = active.portrait.accent;
        Widgets.DrawBoxSolid(panel, KitStyle.Fill(accent));
        Widgets.DrawBoxSolid(new Rect(chosenCard.x, chosenCard.yMax - 2, chosenCard.width, 14), KitStyle.Fill(accent));
        active.Draw(chosenCard, look, true);
        if (details?.kit != active.kit) details = new KitDetails(active);
        details.Draw(panel);

        void Line(float x1, float y1, float x2, float y2) =>
            Widgets.DrawBoxSolid(Rect.MinMaxRect(x1, y1, x2, y2), accent);
        Line(chosenCard.x - 1, chosenCard.y - 2, chosenCard.xMax + 1, chosenCard.y);
        Line(chosenCard.x - 2, chosenCard.y - 2, chosenCard.x, panel.y + 2);
        Line(chosenCard.xMax, chosenCard.y - 2, chosenCard.xMax + 2, panel.y + 2);
        Line(panel.x, panel.y, chosenCard.x, panel.y + 2);
        Line(chosenCard.xMax, panel.y, panel.xMax, panel.y + 2);
        Line(panel.x, panel.y, panel.x + 2, panel.yMax);
        Line(panel.xMax - 2, panel.y, panel.xMax, panel.yMax);
        Line(panel.x, panel.yMax - 2, panel.xMax, panel.yMax);
        DoBottomButtons(rect);
    }

    public override bool CanDoNext() => selected != null && base.CanDoNext();

    public override void DoNext()
    {
        chosen?.Invoke(selected);
        base.DoNext();
    }
}

public class ColonyKitWindow : Window
{
    public readonly ColonyKitDef kit;
    private readonly KitCard card;
    private readonly KitDetails details;

    public ColonyKitWindow(ColonyKitDef kit)
    {
        this.kit = kit;
        card = new KitCard(kit);
        details = new KitDetails(card);
        doCloseX = doCloseButton = true;
        absorbInputAroundWindow = true;
    }

    public override Vector2 InitialSize => new(Mathf.Min(1500, UI.screenWidth - 40), Mathf.Min(900, UI.screenHeight - 40));

    public override void WindowUpdate()
    {
        base.WindowUpdate();
        card.portrait.Prepare();
    }

    public override void DoWindowContents(Rect rect)
    {
        rect.yMin += 14;
        rect.yMax -= 50;
        float width = Mathf.Min(rect.height * .56f, rect.width * .26f);
        var side = new Rect(0, rect.y, width, rect.height);
        card.DrawPicture(side, side.height, bright: true);
        var panel = new Rect(side.xMax, rect.y, rect.width - side.xMax, rect.height);
        Widgets.DrawBoxSolid(panel, KitStyle.Fill(card.portrait.accent));
        details.Draw(panel, named: false);
        GUI.color = card.portrait.accent;
        Widgets.DrawBox(rect, 2);
        GUI.color = Color.white;
    }

    public override void PostClose()
    {
        card.portrait.Dispose();
        base.PostClose();
    }
}

public static partial class ColonyKits
{
    public static IEnumerable<ColonyKitDef> All =>
        DefDatabase<ColonyKitDef>.AllDefsListForReading.OrderBy(kit => kit.order);
}
