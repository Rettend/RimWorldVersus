using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class KitDetails(ColonyKitDef kit, bool showDescription = true)
{
    internal readonly ColonyKitDef kit = kit;
    private static readonly Color Gold = new(1f, .84f, .56f);
    private static readonly Color Muted = new(.75f, .79f, .84f);
    private readonly List<Row> rows = new();
    private Vector2 scroll;
    private float width, height;

    private record Row(Rect rect, string label, Color color, Def def = null, ThingDef stuff = null,
        string count = null, bool icon = false, bool inherited = false);

    internal void Draw(Rect rect)
    {
        if (width != rect.width)
        {
            width = rect.width;
            Layout();
        }
        Widgets.DrawBoxSolid(rect, new Color(.07f, .085f, .1f, .74f));
        Widgets.BeginScrollView(rect, ref scroll, new Rect(0, 0, width - 18, height));
        foreach (var row in rows)
        {
            var r = row.rect;
            if (r.yMax < scroll.y || r.y > scroll.y + rect.height) continue;
            if (row.def != null && Mouse.IsOver(r))
            {
                Widgets.DrawHighlight(r);
                var def = row.def;
                TooltipHandler.TipRegion(r, () => def.LabelCap.Colorize(ColoredText.TipSectionTitleColor) +
                    "\n\n" + (def is GeneDef gene ? gene.DescriptionFull : def.description), def.shortHash);
                if (Widgets.ButtonInvisible(r))
                    Find.WindowStack.Add(def is ThingDef thing ? new Dialog_InfoCard(thing, row.stuff) : new Dialog_InfoCard(def));
            }
            if (row.def is GeneDef g)
            {
                var bg = g.biostatArc != 0 ? GeneUIUtility.GeneBackground_Archite :
                    row.inherited ? GeneUIUtility.GeneBackground_Endogene : GeneUIUtility.GeneBackground_Xenogene;
                GUI.DrawTexture(r, bg.Texture);
                Widgets.DefIcon(r, g, scale: .9f, color: g.IconColor);
                continue;
            }
            if (row.icon)
            {
                var icon = new Rect(r.x, r.y, 23, 23);
                if (row.def is MemeDef meme) GUI.DrawTexture(icon, meme.Icon);
                else Widgets.DefIcon(icon, row.def, row.stuff);
                r.xMin += 29;
            }
            if (row.count != null)
            {
                Text.Anchor = TextAnchor.UpperRight;
                Widgets.Label(r, row.count);
                Text.Anchor = TextAnchor.UpperLeft;
                r.xMax -= 40;
            }
            GUI.color = row.color;
            Widgets.Label(r, row.label);
            GUI.color = Color.white;
        }
        Widgets.EndScrollView();
    }

    private void Layout()
    {
        rows.Clear();
        const float gap = 22;
        float col = (width - 18 - gap) / (kit.Open ? 2 : 4), x = gap, y = 10, w = col - gap;
        height = 0;
        void Next()
        {
            height = Mathf.Max(height, y + 10);
            y = 10;
            x += col;
        }
        void Add(string text, Color? color = null, Def def = null, bool icon = false, ThingDef stuff = null, string count = null)
        {
            if (text.NullOrEmpty()) return;
            float h = Mathf.Max(23, Text.CalcHeight(text, w - (icon ? 29 : 0) - (count != null ? 40 : 0)));
            rows.Add(new Row(new Rect(x, y, w, h), text, color ?? Color.white, def, stuff, count, icon));
            y += h + 2;
        }
        void Heading(string text)
        {
            if (y > 10) y += 10;
            Add(text, Gold);
            y += 3;
        }
        void Genes(List<GeneDef> genes, bool inherited = false)
        {
            if (genes.Count == 0) return;
            int perLine = Mathf.FloorToInt(w / 31);
            for (int i = 0; i < genes.Count; i++)
            {
                if (i > 0 && i % perLine == 0) y += 31;
                rows.Add(new Row(new Rect(x + i % perLine * 31, y, 29, 29), null, Color.white, genes[i], inherited: inherited));
            }
            y += 35;
        }
        void Notes(IEnumerable<KitNote> notes)
        {
            foreach (var note in notes)
            {
                Add(note.title, ColorLibrary.SkyBlue);
                Add(note.text);
                y += 6;
            }
        }

        Heading(kit.Open ? kit.LabelCap : "MpVersusKitFounders".Translate());
        if (kit.Open && showDescription) Add(kit.Summary);
        foreach (var f in kit.founders)
        {
            Add(f.xenotype == null ? f.label : f.label + ", " + f.xenotype.LabelCap, ColorLibrary.SkyBlue, f.xenotype);
            Add(string.Join(", ", f.skills.Select(s => s.skill.LabelCap + " " + s.minLevel)));
            if (f.xenotype != null) Genes(f.xenotype.AllGenes, f.xenotype.inheritable);
            Genes(f.xenogenes);
            Add(f.note, Muted);
            if (f.implant != null) Add(f.implant.LabelCap);
            if (f.title != null) Add(f.title.LabelCap + ", " + "MpVersusKitHonor".Translate(f.unspentHonor));
            if (f.tribalChildhood) Add("MpVersusKitTribal".Translate());
            Add("MpVersusKitClothes".Translate() + ": " + string.Join(", ", f.wear.Select(i => GenLabel.ThingLabel(i.thing, i.stuff))), Muted);
            y += 9;
        }
        void Research(IEnumerable<ResearchProjectDef> projects)
        {
            Heading("MpVersusKitResearch".Translate());
            foreach (var tech in projects) Add(tech.LabelCap, null, tech);
        }
        if (kit.Open)
            Research(DefDatabase<ResearchProjectDef>.AllDefsListForReading
                .Where(project => FactionDefOf.PlayerColony.startingResearchTags.Any(project.HasTag)));
        Next();

        Heading("MpVersusKitSupplies".Translate());
        foreach (var item in kit.supplies)
        {
            Add(GenLabel.ThingLabel(item.thing, item.stuff).CapitalizeFirst(), null, item.thing, true, item.stuff, item.count.ToString());
            Genes(item.genes);
        }
        foreach (var animal in kit.animals)
            Add(((animal.newborn ? "MpVersusKitNewborn".Translate() + " " : "") +
                animal.kind.GetLabelGendered(animal.gender)).CapitalizeFirst(), null, animal.kind.race, true, count: "1");
        if (!kit.Open) Research(kit.research);
        Next();

        var ideo = kit.ideology;
        if (ideo != null)
        {
            Heading(ideo.name);
            Add(ideo.meme.LabelCap + ", " + ideo.style.LabelCap, ColorLibrary.SkyBlue, ideo.meme, true);
            Add(ideo.effects);
            y += 6;
            Add("MpVersusKitFestival".Translate() + ": " + ideo.ritualName, Muted);
            Add(ideo.reward.LabelCap);
            Add("MpVersusKitRelic".Translate() + ": " + ideo.relicName, Muted, ideo.relic, true);
            Heading("MpVersusKitReforms".Translate());
            Notes(ideo.path);
        }
        Next();

        if (!kit.Open)
        {
            Heading("MpVersusKitOpening".Translate());
            if (showDescription) Add(kit.Summary, Muted);
            Add(kit.opening);
            Heading("MpVersusKitWeakness".Translate());
            Add(kit.weakness);
            Heading("MpVersusKitMilestones".Translate());
            Notes(kit.milestones);
        }
        Next();
    }
}