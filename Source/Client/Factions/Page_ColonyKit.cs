using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Multiplayer.Client.Factions;

public class Page_ColonyKit : Page
{
    public ColonyKitDef selected;
    public Action<ColonyKitDef> chosen;
    public Func<ColonyKitDef, IEnumerable<string>> pickedBy;

    private ColonyKitDef[] kits;
    private Card[] cards;
    private KitDetails details;
    private string openPicks;
    private int refresh;

    public override string PageTitle => "MpVersusChooseKit".Translate();
    public override Vector2 InitialSize => new(UI.screenWidth - 16, UI.screenHeight - 16);

    public override void PreOpen()
    {
        preventDrawTutor = true;
        base.PreOpen();
        kits = ColonyKits.All.ToArray();
        cards = kits.Where(k => !k.Open).Select(k => new Card(k)).ToArray();
        selected ??= kits[0];
        refresh = 0;
    }

    public override void PostClose()
    {
        foreach (var card in cards) card.portrait.Dispose();
        details = null;
        base.PostClose();
    }

    private string Picks(ColonyKitDef kit)
    {
        string names = string.Join(", ", pickedBy(kit) ?? Enumerable.Empty<string>());
        return names.Length == 0 ? null : "MpVersusKitPicked".Translate(names).ToString();
    }

    public override void DoWindowContents(Rect rect)
    {
        if (pickedBy != null && Time.frameCount >= refresh)
        {
            foreach (var card in cards) card.picks = Picks(card.kit);
            openPicks = Picks(kits.Last());
            refresh = Time.frameCount + 30;
        }
        var e = Event.current;
        if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.LeftArrow || e.keyCode == KeyCode.RightArrow))
        {
            selected = kits[(Array.IndexOf(kits, selected) + (e.keyCode == KeyCode.LeftArrow ? -1 : 1) + kits.Length) % kits.Length];
            SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
            e.Use();
        }

        DrawPageTitle(rect);
        var open = kits.Last();
        var button = new Rect(245, 0, 192, 33);
        if (Widgets.ButtonText(button, open.LabelCap + " (" + open.focus + ")")) selected = open;
        if (selected.Open) Widgets.DrawBox(button, 2);
        if (openPicks != null) Widgets.Label(new Rect(button.xMax + 14, 6, rect.width - button.xMax - 230, 46), openPicks);

        float gap = rect.width >= 1500 ? 10 : 6;
        float width = (rect.width + gap) / cards.Length - gap;
        float image = Mathf.Min(width * .81f, rect.height * .2f);
        bool tall = rect.height >= 900;
        float height = image + (tall ? 324 : 268);
        foreach (var card in cards)
        {
            if (card.picks == null) continue;
            height += 25;
            break;
        }
        float bottom = 42 + height;
        for (int i = 0; i < cards.Length; i++)
        {
            var card = cards[i];
            var r = new Rect(i * (width + gap), 42, width, height);
            if (card.Draw(r, image, tall, selected == card.kit)) selected = card.kit;
        }

        if (details?.kit != selected) details = new KitDetails(selected);
        details.Draw(new Rect(0, bottom + 10, rect.width, rect.height - bottom - 58));
        if (selected.quote != null)
        {
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = new Color(.8f, .83f, .86f);
            Widgets.Label(new Rect(160, rect.height - 42, rect.width - 320, 44), selected.quote);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
        }
        DoBottomButtons(rect);
    }

    private sealed class Card(ColonyKitDef kit)
    {
        internal readonly ColonyKitDef kit = kit;
        internal readonly KitPortrait portrait = new(kit);
        internal string picks;
        private readonly string silver = kit.supplies.First(s => s.thing == ThingDefOf.Silver).count + " " + ThingDefOf.Silver.label;
        private readonly string[] skills = kit.founders.Select(f =>
        {
            var top = f.skills.OrderByDescending(s => s.minLevel).First();
            return top.skill.LabelCap + " " + top.minLevel;
        }).ToArray();

        internal bool Draw(Rect rect, float image, bool tall, bool chosen)
        {
            Color accent = portrait.accent;
            Color dark = new(.075f, .09f, .11f);
            Widgets.DrawBoxSolid(rect, chosen ? Color.Lerp(dark, accent, .14f) : dark);
            portrait.Draw(new Rect(rect.x, rect.y, rect.width, image));
            float y = rect.y + image + 2;
            void Line(string text, Color color, float height, TextAnchor anchor = TextAnchor.MiddleCenter)
            {
                Text.Anchor = anchor;
                GUI.color = color;
                Widgets.Label(new Rect(rect.x + 7, y, rect.width - 14, height), text);
                y += height;
            }
            Text.Font = GameFont.Medium;
            Line(kit.LabelCap, accent, 32);
            Text.Font = GameFont.Small;
            var xenotype = kit.founders[0].xenotype;
            if (tall)
            {
                float start = rect.center.x - (xenotype.LabelCap.ToString().GetWidthCached() + 26) / 2;
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(start, y + 2, 22, 22), xenotype.Icon);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(start + 26, y, rect.xMax - start - 26, 26), xenotype.LabelCap);
                y += 26;
            }
            Line(kit.focus, Color.white, 42);
            void Rule()
            {
                GUI.color = Color.white;
                Widgets.DrawBoxSolid(new Rect(rect.x + 10, y + 3, rect.width - 20, 1), new Color(1, 1, 1, .2f));
                y += 8;
            }
            Rule();
            float row = tall ? 29 : 23;
            for (int i = 0; i < skills.Length; i++)
            {
                var role = kit.founders[i].label;
                if (role.GetWidthCached() + skills[i].GetWidthCached() > rect.width - 18)
                {
                    Line(role, Color.white, row);
                    continue;
                }
                Line(role, Color.white, row, TextAnchor.MiddleLeft);
                y -= row;
                Line(skills[i], accent, row, TextAnchor.MiddleRight);
            }
            Rule();
            void Item(ThingDef def, string label)
            {
                float offset = (rect.width - label.GetWidthCached() - 26) / 2;
                GUI.color = Color.white;
                if (offset >= 4)
                {
                    Widgets.ThingIcon(new Rect(rect.x + offset, y + (row - 22) / 2, 22, 22), def);
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(rect.x + offset + 26, y, rect.width - offset - 26, row), label);
                    y += row;
                }
                else Line(label, Color.white, row);
            }
            Item(kit.signatureItem, kit.signature);
            Item(ThingDefOf.Silver, silver);
            y += 3;
            Line(kit.weaknessShort, new Color(1, .63f, .55f), 24);
            if (kit.goodForNewPlayers) Line("MpVersusKitBeginner".Translate(), new Color(.65f, .91f, .65f), 24);
            if (picks != null)
            {
                y = rect.yMax - 27;
                if (picks.GetWidthCached() > rect.width - 14)
                {
                    TooltipHandler.TipRegion(rect, picks);
                    Line("MpVersusKitTaken".Translate(), Color.white, 24);
                }
                else Line(picks, Color.white, 24);
            }
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.DrawHighlightIfMouseover(rect);
            GUI.color = chosen ? accent : new Color(1, 1, 1, .18f);
            Widgets.DrawBox(rect, chosen ? 3 : 1);
            GUI.color = Color.white;
            return Widgets.ButtonInvisible(rect);
        }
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
    private KitPortrait portrait;
    private KitDetails details;
    private readonly string summary;

    public ColonyKitWindow(ColonyKitDef kit)
    {
        this.kit = kit;
        summary = kit.Summary;
        doCloseX = doCloseButton = true;
        absorbInputAroundWindow = true;
    }

    public override Vector2 InitialSize => new(Mathf.Min(1640, UI.screenWidth - 40), Mathf.Min(970, UI.screenHeight - 40));

    public override void DoWindowContents(Rect rect)
    {
        if (!kit.Open)
        {
            portrait ??= new KitPortrait(kit);
            portrait.Draw(new Rect(0, 0, 194, 140));
        }
        float x = kit.Open ? 0 : 212;
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(x, 4, rect.width - x - 40, 40), kit.LabelCap + ": " + kit.focus);
        Text.Font = GameFont.Small;
        Widgets.Label(new Rect(x, 48, rect.width - x - 40, 80), summary);
        if (kit.quote != null)
        {
            GUI.color = new Color(.8f, .83f, .86f);
            Widgets.Label(new Rect(x, 100, rect.width - x - 40, 48), kit.quote);
            GUI.color = Color.white;
        }
        details ??= new KitDetails(kit, showDescription: false);
        details.Draw(new Rect(0, 150, rect.width, rect.height - 205));
    }

    public override void PostClose()
    {
        portrait?.Dispose();
        details = null;
        base.PostClose();
    }
}

public static partial class ColonyKits
{
    public static IEnumerable<ColonyKitDef> All =>
        DefDatabase<ColonyKitDef>.AllDefsListForReading.OrderBy(kit => kit.order);
}
