using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

[StaticConstructorOnStartup]
internal static class KitStyle
{
    internal static readonly Color Muted = new(.74f, .77f, .8f);
    internal static readonly Color Bad = new(1f, .60f, .52f);
    internal static readonly Color Good = new(.62f, .88f, .58f);
    internal static readonly Color Dark = new(.066f, .078f, .092f);
    internal static readonly Texture2D Warning = ContentFinder<Texture2D>.Get("UI/Widgets/Warning");
    internal static readonly Texture2D Fade = MakeFade();

    internal static Color Fill(Color accent) => Color.Lerp(Dark, accent, .07f);

    private static Texture2D MakeFade()
    {
        var texture = new Texture2D(1, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "KitFade" };
        for (int y = 0; y < 64; y++)
        {
            float t = 1 - y / 63f;
            texture.SetPixel(0, y, new Color(1, 1, 1, Mathf.Clamp01(t * t * (3 - 2 * t) * 1.15f)));
        }
        texture.Apply();
        return texture;
    }

    internal static void Label(Rect rect, string text, Color color, TextAnchor anchor = TextAnchor.UpperLeft)
    {
        Text.Anchor = anchor;
        GUI.color = color;
        Widgets.Label(rect, text);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
    }
}

internal sealed class KitCard
{
    // Shared by every card on the page so their rows line up.
    internal readonly struct Look
    {
        internal readonly float height, image, row, pad, focus, picks;
        internal readonly bool heads, icons;

        internal Look(KitCard[] cards, float width, float slim, float space)
        {
            bool small = space < 700;
            row = small ? 19 : space < 800 ? 22 : 26;
            pad = width < 200 ? 4 : 7;
            var kits = cards.Where(c => !c.kit.Open).ToList();
            float room = width - pad * 2;
            focus = kits.Any(c => c.kit.focus.GetWidthCached() > width - 6) ? 42 : 23;
            heads = kits.All(c => Enumerable.Range(0, 3).All(i => c.kit.founders[i].label.GetWidthCached() + c.skills[i].GetWidthCached() + 30 <= room));
            icons = kits.All(c => Mathf.Max(c.kit.signature.GetWidthCached(), c.kit.weaknessShort.GetWidthCached()) + 26 <= room);
            picks = 0;
            foreach (var card in cards)
                if (!card.picks.NullOrEmpty())
                    picks = Mathf.Max(picks, Mathf.Min(60, Text.CalcHeight(card.PicksText, (card.kit.Open ? slim : width) - 8) + 6));
            float rows = row * 6 + (small ? 14 : 21);
            // The details need about 415 without scrolling, the pictures get the rest.
            height = Mathf.Min((small ? space * .535f : Mathf.Max(space * .555f, space - 427)) + picks / 2, width * 2 + rows + picks);
            image = height - rows - picks;
        }
    }

    internal readonly ColonyKitDef kit;
    internal readonly KitPortrait portrait;
    internal string picks;
    private readonly string silver;
    private readonly string[] skills;
    private readonly int carrier;

    internal KitCard(ColonyKitDef kit)
    {
        this.kit = kit;
        portrait = new KitPortrait(kit);
        silver = kit.supplies.First(s => s.thing == ThingDefOf.Silver).count.ToString();
        carrier = kit.founders.FindIndex(f => f.implant != null && f.implant.addsHediff.spawnThingOnRemoved == kit.signatureItem);
        skills = kit.founders.Select(f => f.skills.MaxBy(s => s.minLevel)).Select(s => s.skill.LabelCap + " " + s.minLevel).ToArray();
    }

    internal string PicksText => "MpVersusKitPicked".Translate(picks);

    internal void DrawPicture(Rect rect, float image, bool bright, float focus = 23)
    {
        var picture = new Rect(rect.x, rect.y, rect.width, image);
        GUI.color = bright ? Color.white : new Color(.84f, .84f, .84f);
        portrait.Draw(picture);
        float fade = Mathf.Min(image * .5f, focus + 95);
        GUI.color = KitStyle.Fill(portrait.accent);
        GUI.DrawTexture(new Rect(rect.x, picture.yMax - fade, rect.width, fade + 1), KitStyle.Fade);
        GUI.color = Color.white;

        float y = picture.yMax - focus - 34;
        Text.Font = GameFont.Medium;
        if (kit.LabelCap.ToString().GetWidthCached() > rect.width - 6) Text.Font = GameFont.Small;
        KitStyle.Label(new Rect(rect.x + 2, y, rect.width - 4, 34), kit.LabelCap, portrait.accent, TextAnchor.MiddleCenter);
        Text.Font = GameFont.Small;
        KitStyle.Label(new Rect(rect.x + 4, y + 32, rect.width - 8, focus), kit.focus, Color.white, TextAnchor.UpperCenter);

        var tag = new Rect(rect.x, rect.y, rect.width, 28);
        GUI.color = new Color(0, 0, 0, .5f);
        GUI.DrawTexture(tag, BaseContent.WhiteTex);
        GUI.color = Color.white;
        float right = silver.GetWidthCached();
        var coin = new Rect(tag.xMax - right - 7, tag.y, right + 4, tag.height);
        KitStyle.Label(coin, silver, Color.white, TextAnchor.MiddleLeft);
        Widgets.ThingIcon(new Rect(coin.x - 23, tag.y + 4, 20, 20), ThingDefOf.Silver);
        if (kit.founders.Count == 0) return;
        var xenotype = kit.founders[0].xenotype;
        float space = coin.x - 26 - tag.x;
        bool icon = xenotype.LabelCap.ToString().GetWidthCached() + 30 <= space;
        if (icon) GUI.DrawTexture(new Rect(tag.x + 4, tag.y + 3, 22, 22), xenotype.Icon);
        KitStyle.Label(new Rect(tag.x + (icon ? 29 : 5), tag.y, space, tag.height), xenotype.LabelCap, Color.white, TextAnchor.MiddleLeft);
    }

    internal bool Draw(Rect rect, Look look, bool selected)
    {
        var accent = portrait.accent;
        bool over = Mouse.IsOver(rect);
        Widgets.DrawBoxSolid(rect, selected ? KitStyle.Fill(accent) : KitStyle.Dark);
        if (look.picks > 0 && !picks.NullOrEmpty())
        {
            var band = new Rect(rect.x, rect.y, rect.width, look.picks);
            Widgets.DrawBoxSolid(band, Color.Lerp(accent, Color.black, .55f));
            KitStyle.Label(band.ContractedBy(4, 0), PicksText, Color.white, TextAnchor.MiddleCenter);
        }
        var body = rect;
        if (!picks.NullOrEmpty()) body.yMin += look.picks;
        float y = rect.y + look.picks + look.image;
        DrawPicture(body, y - body.y, bright: selected || over, look.focus);
        y += 4;
        float left = rect.x + look.pad, wide = rect.width - look.pad * 2;

        if (kit.Open)
        {
            KitStyle.Label(new Rect(left, y + 4, wide, look.row * 4 + 8), "MpVersusKitOpen".Translate(), KitStyle.Muted, TextAnchor.UpperCenter);
        }
        else
        {
            for (int i = 0; i < skills.Length; i++)
            {
                var line = new Rect(left, y, wide, look.row);
                KitStyle.Label(line, skills[i], accent, TextAnchor.MiddleRight);
                if (look.heads)
                {
                    portrait.DrawFounder(new Rect(line.x - 3, y, look.row, look.row), i, head: true);
                    line.xMin += 26;
                }
                KitStyle.Label(line, kit.founders[i].label, Color.white, TextAnchor.MiddleLeft);
                y += look.row;
            }
            y += 3;
            Widgets.DrawBoxSolid(new Rect(left, y, wide, 1), new Color(1, 1, 1, .14f));
            y += 3;
            Row(kit.signature, Color.white, icon =>
            {
                if (carrier < 0) Widgets.ThingIcon(icon, kit.signatureItem);
                else portrait.DrawFounder(icon, carrier, head: true);
            });
            Row(kit.weaknessShort, KitStyle.Bad, icon => GUI.DrawTexture(icon.ContractedBy(2), KitStyle.Warning));
        }
        if (kit.goodForNewPlayers)
        {
            string beginner = "MpVersusKitBeginner".Translate();
            y = rect.yMax - look.row - 3;
            if (kit.Open) KitStyle.Label(new Rect(left, y - 14, wide, look.row + 14), beginner, KitStyle.Good, TextAnchor.LowerCenter);
            else Row(beginner, KitStyle.Good, icon => GUI.DrawTexture(icon.ContractedBy(3), Widgets.CheckboxOnTex));
        }

        void Row(string text, Color color, System.Action<Rect> icon)
        {
            var line = new Rect(left, y, wide, look.row);
            if (look.icons)
            {
                float size = Mathf.Min(24, look.row);
                icon(new Rect(left + 10 - size / 2, y + (look.row - size) / 2, size, size));
                line.xMin += 26;
            }
            KitStyle.Label(line, text, color, TextAnchor.MiddleLeft);
            y += look.row;
        }

        if (!selected)
        {
            GUI.color = over ? accent : new Color(1, 1, 1, .2f);
            Widgets.DrawBox(rect);
            GUI.color = Color.white;
        }
        return Widgets.ButtonInvisible(rect);
    }
}