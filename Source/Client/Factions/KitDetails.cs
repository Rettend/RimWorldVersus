using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class KitDetails(KitCard card)
{
    private const float Pad = 14, Header = 40;
    internal readonly ColonyKitDef kit = card.kit;
    private readonly List<(Rect rect, Action<Rect> draw)> parts = new();
    private readonly Color accent = card.portrait.accent;
    private Vector2 scroll;
    private Vector2 size;
    private float x, y, width, content;

    internal void Draw(Rect rect, bool named = true)
    {
        var head = new Rect(rect.x + Pad, rect.y + 6, rect.width - Pad * 2, Header - 6);
        Text.Font = GameFont.Medium;
        float name = named ? kit.LabelCap.ToString().GetWidthCached() + 18 : 0;
        if (named) KitStyle.Label(head, kit.LabelCap, accent, TextAnchor.MiddleLeft);
        Text.Font = GameFont.Small;
        KitStyle.Label(new Rect(head.x + name, head.y + 2, head.width - name, head.height), kit.quote ?? "", KitStyle.Muted, TextAnchor.MiddleLeft);

        var view = new Rect(rect.x, rect.y + Header, rect.width - 3, rect.height - Header - 4);
        if (size != view.size)
        {
            size = view.size;
            Layout(view.width);
            if (content > view.height) Layout(view.width - 16);
        }
        Widgets.BeginScrollView(view, ref scroll, new Rect(0, 0, view.width - (content > view.height ? 16 : 0), content));
        foreach (var (place, draw) in parts)
            if (place.yMax >= scroll.y && place.y <= scroll.y + view.height) draw(place);
        Widgets.EndScrollView();
    }

    private void Layout(float total)
    {
        parts.Clear();
        content = 0;
        total -= Pad * 2;
        bool stacked = total < 1500;
        const float gap = 26;
        if (stacked)
        {
            float left = total * .36f;
            Column(Pad, left - gap, 0, Overview);
            Column(Pad + left, total - left, 0, Crew);
            float half = content + 14, second = total * .45f;
            Column(Pad, second - gap, half, Beliefs);
            Column(Pad + second, total - second, half, Later);
            return;
        }
        if (kit.Open)
        {
            Column(Pad, total * .4f - gap, 0, Overview);
            Column(Pad + total * .4f, total * .6f, 0, Crew);
            return;
        }
        float a = total * .22f, b = total * .35f, c = total * .205f;
        Column(Pad, a - gap, 0, Overview);
        Column(Pad + a, b - gap, 0, Crew);
        Column(Pad + a + b, c - gap, 0, Beliefs);
        Column(Pad + a + b + c, total - a - b - c, 0, Later);
    }

    private void Column(float left, float wide, float top, Action fill)
    {
        x = left;
        y = top;
        width = wide;
        fill();
        content = Mathf.Max(content, y + 6);
    }

    private void Add(float height, Action<Rect> draw)
    {
        parts.Add((new Rect(x, y, width, height), draw));
        y += height;
    }

    private void Words(string text, Color? color = null)
    {
        if (text.NullOrEmpty()) return;
        var ink = color ?? Color.white;
        Add(Text.CalcHeight(text, width), r => KitStyle.Label(r, text, ink));
    }

    private void Heading(string text, Color? color = null)
    {
        if (y > 0) y += 8;
        var ink = color ?? accent;
        Add(27, r =>
        {
            KitStyle.Label(r, text, ink);
            Widgets.DrawBoxSolid(new Rect(r.x, r.y + 22, r.width, 1), new Color(ink.r, ink.g, ink.b, .35f));
        });
    }

    private void Overview()
    {
        Words(kit.Summary);
        if (!kit.Open)
        {
            Heading("MpVersusKitOpening".Translate());
            Words(kit.opening);
            Heading("MpVersusKitWeakness".Translate(), KitStyle.Bad);
            Words(kit.weakness);
        }
        Research();
    }

    private void Crew()
    {
        if (kit.founders.Count > 0) Founders();
        var basics = ColonyKits.All.First(k => k.Open).supplies;
        var special = kit.supplies.Where(s => kit.Open || basics.All(b => b.thing != s.thing)).ToList();
        Heading("MpVersusKitSupplies".Translate());
        if (special.Count + kit.animals.Count > 0)
        {
            var flow = new Flow(this, 27);
            foreach (var item in special)
            {
                string label = GenLabel.ThingLabel(item.thing, item.stuff, item.count);
                if (item.genes.Count > 0) label += ": " + item.genes.Select(g => g.label).ToCommaList();
                flow.Add(label.CapitalizeFirst(), Color.white, item.thing, item.stuff);
            }
            foreach (var animal in kit.animals)
                flow.Add(((animal.newborn ? "MpVersusKitNewborn".Translate() + " " : "") + animal.kind.GetLabelGendered(animal.gender)).CapitalizeFirst(),
                    Color.white, animal.kind.race);
            flow.End();
        }
        if (kit.Open) return;
        var row = new Flow(this, 26, 8);
        foreach (var item in kit.supplies.Except(special)) row.Add(item.count > 1 ? item.count.ToString() : "", Color.white, item.thing, item.stuff);
        row.End();
    }

    private void Research()
    {
        var usual = DefDatabase<ResearchProjectDef>.AllDefsListForReading.Where(p => FactionDefOf.PlayerColony.startingResearchTags.Any(p.HasTag)).ToList();
        Heading("MpVersusKitResearch".Translate());
        void Group(string label, Color color, List<ResearchProjectDef> projects)
        {
            if (projects.Count == 0) return;
            var flow = new Flow(this, 19, 12);
            if (label != null) flow.Add(label, color);
            foreach (var project in projects) flow.Add(project.LabelCap, Color.white, project);
            flow.End();
        }
        if (kit.Open)
        {
            Group(null, default, usual);
            return;
        }
        Group("MpVersusKitExtra".Translate(), KitStyle.Good, kit.research.Except(usual).ToList());
        Group("MpVersusKitUsual".Translate(), KitStyle.Muted, kit.research.Intersect(usual).ToList());
        Group("MpVersusKitMissing".Translate(), KitStyle.Bad, usual.Except(kit.research).ToList());
    }

    private void Founders()
    {
        float left = x, top = y, all = width, bottom = y;
        // The founder with the special xenotype has the most genes to show.
        float main = Mathf.Max((all - 40) * .42f, 154), others = (all - 40 - main) / 2;
        for (int i = 0; i < kit.founders.Count; i++)
        {
            width = i == 0 ? main : others;
            x = left + (i == 0 ? 0 : main + 20 + (i - 1) * (others + 20));
            y = top;
            Founder(i);
            bottom = Mathf.Max(bottom, y);
        }
        x = left;
        y = bottom;
        width = all;
        Words(kit.founders[0].note, KitStyle.Muted);
    }

    private void Founder(int index)
    {
        var founder = kit.founders[index];
        const float face = 56;
        var kind = founder.xenotype ?? XenotypeDefOf.Baseliner;
        Add(face + 5, r =>
        {
            var frame = new Rect(r.x, r.y, face, face);
            Widgets.DrawBoxSolid(frame, new Color(0, 0, 0, .35f));
            card.portrait.DrawFounder(frame, index);
            GUI.color = new Color(1, 1, 1, .2f);
            Widgets.DrawBox(frame);
            GUI.color = Color.white;
            var side = new Rect(frame.xMax + 8, r.y + face / 2 - 24, r.width - face - 8, 24);
            KitStyle.Label(side, founder.label, Color.white, TextAnchor.MiddleLeft);
            side.y += 23;
            Info(side, kind);
            float icon = kind.LabelCap.ToString().GetWidthCached() + 24 <= side.width ? 20 : 0;
            if (icon > 0) GUI.DrawTexture(new Rect(side.x, side.y + 2, 20, 20), kind.Icon);
            side.xMin += icon > 0 ? 24 : 0;
            KitStyle.Label(side, kind.LabelCap, founder.xenotype == null ? KitStyle.Muted : accent, TextAnchor.MiddleLeft);
        });
        foreach (var skill in founder.skills)
        {
            Add(22, r =>
            {
                r.height = 20;
                Widgets.DrawBoxSolid(r, new Color(1, 1, 1, .06f));
                Widgets.DrawBoxSolid(new Rect(r.x, r.y, r.width * skill.minLevel / 20, r.height), new Color(accent.r, accent.g, accent.b, .34f));
                KitStyle.Label(new Rect(r.x + 5, r.y, r.width - 10, r.height), skill.skill.LabelCap, Color.white, TextAnchor.MiddleLeft);
                KitStyle.Label(new Rect(r.x + 5, r.y, r.width - 10, r.height), skill.minLevel.ToString(), Color.white, TextAnchor.MiddleRight);
                TooltipHandler.TipRegion(r, skill.skill.description);
            });
        }
        y += 4;
        // Looks alone, such as skin and hair colors, are left to the xenotype's own window.
        Genes((founder.xenotype?.AllGenes ?? founder.xenogenes).Where(g => g.biostatCpx != 0 || g.biostatMet != 0 || g.biostatArc != 0).ToList(),
            founder.xenotype?.inheritable ?? false);
        if (founder.implant != null)
        {
            var implant = founder.implant.addsHediff.spawnThingOnRemoved;
            Line("MpVersusKitImplant".Translate(implant.label).CapitalizeFirst(), implant);
        }
        if (founder.title != null)
            Line(founder.title.LabelCap + ", " + "MpVersusKitHonor".Translate(founder.unspentHonor), founder.title, FactionDefOf.Empire.RoyalFavorIcon);
        if (founder.tribalChildhood) Line("MpVersusKitTribal".Translate(), null);
    }

    private void Line(string text, Def def, Texture picture = null)
    {
        float icon = picture != null ? 26 : 0;
        Add(Mathf.Max(24, Text.CalcHeight(text, width - icon) + 2), r =>
        {
            if (def != null) Info(r, def);
            if (picture != null) GUI.DrawTexture(new Rect(r.x, r.y + 1, 22, 22), picture);
            r.xMin += icon;
            KitStyle.Label(r, text, Color.white);
        });
    }

    private void Genes(List<GeneDef> genes, bool inherited)
    {
        const float side = 28;
        int across = Mathf.Max(1, Mathf.FloorToInt((width + 2) / (side + 2)));
        for (int i = 0; i < genes.Count; i++)
        {
            var gene = genes[i];
            var background = gene.biostatArc != 0 ? GeneUIUtility.GeneBackground_Archite :
                inherited ? GeneUIUtility.GeneBackground_Endogene : GeneUIUtility.GeneBackground_Xenogene;
            parts.Add((new Rect(x + i % across * (side + 2), y + i / across * (side + 2), side, side), r =>
            {
                Info(r, gene);
                GUI.DrawTexture(r, background.Texture);
                Widgets.DefIcon(r, gene, scale: .9f, color: gene.IconColor);
            }));
        }
        if (genes.Count > 0) y += ((genes.Count - 1) / across + 1) * (side + 2) + 4;
    }

    private void Beliefs()
    {
        var beliefs = kit.ideology;
        if (beliefs == null) return;
        Heading("MpVersusKitBeliefs".Translate() + ": " + beliefs.name);
        void Pair(string label, string value, Def def, Texture picture = null, string kind = null)
        {
            Add(21, r =>
            {
                Info(r, def);
                KitStyle.Label(r, label, KitStyle.Muted, TextAnchor.MiddleLeft);
                r.xMin += 62;
                if (picture != null) GUI.DrawTexture(new Rect(r.x, r.y + 1, 20, 20), picture);
                else if (def is ThingDef) Widgets.DefIcon(new Rect(r.x, r.y + 1, 20, 20), def);
                r.xMin += 24;
                KitStyle.Label(r, value, Color.white, TextAnchor.MiddleLeft);
                if (kind == null) return;
                r.xMin += value.GetWidthCached() + 8;
                KitStyle.Label(r, kind, KitStyle.Muted, TextAnchor.MiddleLeft);
            });
        }
        Pair("MpVersusKitMeme".Translate(), beliefs.meme.LabelCap, beliefs.meme, beliefs.meme.Icon);
        Pair("MpVersusKitStyle".Translate(), beliefs.style.LabelCap, beliefs.style, beliefs.style.Icon);
        var festival = beliefs.ritualPattern;
        Pair("MpVersusKitFestival".Translate(), beliefs.ritualName, festival ?? (Def)beliefs.ritual,
            festival?.Icon ?? beliefs.ritual.Icon, festival?.shortDescOverride ?? beliefs.ritual.label);
        Pair("MpVersusKitReward".Translate(), beliefs.reward.LabelCap, beliefs.reward);
        Pair("MpVersusKitRelic".Translate(), beliefs.relicName, beliefs.relic);
        y += 4;
        Words(beliefs.effects);
        Heading("MpVersusKitReforms".Translate());
        Notes(beliefs.path);
    }

    private void Later()
    {
        if (kit.milestones.Count == 0) return;
        Heading("MpVersusKitMilestones".Translate());
        Notes(kit.milestones);
    }

    private void Notes(List<KitNote> notes)
    {
        foreach (var note in notes)
        {
            Words(note.title, Color.white);
            Words(note.text, KitStyle.Muted);
            y += 5;
        }
    }

    private static void Info(Rect rect, Def def, ThingDef stuff = null)
    {
        if (!Mouse.IsOver(rect)) return;
        Widgets.DrawHighlight(rect);
        TooltipHandler.TipRegion(rect, () =>
        {
            string title = def is RitualPatternDef festival ? festival.shortDescOverride.CapitalizeFirst() : def.LabelCap;
            string text = def switch
            {
                GeneDef gene => gene.DescriptionFull,
                RitualAttachableOutcomeEffectDef reward => reward.effectDesc.CapitalizeFirst(),
                RitualPatternDef pattern => pattern.descOverride,
                _ => def.description
            };
            return title.Colorize(ColoredText.TipSectionTitleColor) + (text.NullOrEmpty() ? "" : "\n\n" + text);
        }, def.shortHash);
        if (!def.description.NullOrEmpty() && Widgets.ButtonInvisible(rect))
            Find.WindowStack.Add(def is ThingDef thing ? new Dialog_InfoCard(thing, stuff) : new Dialog_InfoCard(def));
    }

    // Places entries side by side and starts a new line when one no longer fits.
    private sealed class Flow(KitDetails owner, float height, float gap = 16)
    {
        private float at;

        internal void Add(string text, Color color, Def def = null, ThingDef stuff = null)
        {
            float icon = def is ThingDef ? height - 4 : 0;
            float words = text.Length == 0 ? 0 : text.GetWidthCached() + 1;
            float wide = icon + (icon > 0 && words > 0 ? 5 : 0) + words;
            if (at > 0 && at + wide > owner.width)
            {
                at = 0;
                owner.y += height;
            }
            owner.parts.Add((new Rect(owner.x + at, owner.y, Mathf.Min(wide, owner.width), height), r =>
            {
                if (def != null) Info(r, def, stuff);
                var slot = new Rect(r.x, r.y + 2, icon, icon);
                if (icon > 0) Widgets.DrawBoxSolid(slot, new Color(1, 1, 1, .12f));
                if (icon > 0) Widgets.DefIcon(slot, def, stuff);
                r.xMin = r.xMax - words;
                KitStyle.Label(r, text, color, TextAnchor.MiddleLeft);
            }));
            at += wide + gap;
        }

        internal void End() => owner.y += height;
    }
}