using System;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class KitPortrait(ColonyKitDef kit) : IDisposable
{
    internal readonly Color accent = new Color32(Convert.ToByte(kit.accent.Substring(0, 2), 16),
        Convert.ToByte(kit.accent.Substring(2, 2), 16), Convert.ToByte(kit.accent.Substring(4, 2), 16), 255);
    private RenderTexture portrait;

    // Build only the render data. ThingMaker, SetXenotype and AddGene all allocate game IDs.
    private Pawn Mannequin()
    {
        var founder = kit.founders[0];
        var pawn = new Pawn
        {
            def = ThingDefOf.Human, kindDef = PawnKindDefOf.Colonist, gender = kit.portraitGender,
            thingIDNumber = -1000000 - kit.order, nameInt = new NameSingle(founder.label)
        };
        pawn.ageTracker = new Pawn_AgeTracker(pawn)
        {
            ageBiologicalTicksInt = 30L * 3600000, cachedLifeStageIndex = pawn.RaceProps.lifeStageAges.Count - 1
        };
        pawn.health = new Pawn_HealthTracker(pawn);
        pawn.story = new Pawn_StoryTracker(pawn)
        {
            bodyType = kit.portraitBody, hairDef = kit.portraitHair,
            headType = DefDatabase<HeadTypeDef>.GetNamed(pawn.gender + "_AverageNormal"),
            hairColor = new Color(.32f, .20f, .14f), skinColorBase = new Color(.82f, .61f, .45f)
        };
        pawn.style = new Pawn_StyleTracker(pawn) { beardDef = BeardDefOf.NoBeard };
        pawn.genes = new Pawn_GeneTracker(pawn) { xenotype = founder.xenotype };
        foreach (var gene in founder.xenotype.AllGenes)
        {
            pawn.genes.endogenes.Add(new Gene { def = gene, pawn = pawn });
            if (gene.fur != null)
            {
                pawn.story.furDef = gene.fur;
                pawn.style.beardDef = DefDatabase<BeardDef>.GetNamed("Bushy");
            }
            if (gene.skinColorOverride.HasValue) pawn.story.skinColorOverride = gene.skinColorOverride;
            if (gene.hairColorOverride.HasValue) pawn.story.hairColor = gene.hairColorOverride.Value;
            if (gene.skinIsHairColor) pawn.story.skinColorOverride = pawn.story.hairColor = new Color(.72f, .52f, .35f);
            var head = gene.forcedHeadTypes?.FirstOrDefault(h => h.gender == pawn.gender || h.gender == Gender.None);
            if (head != null) pawn.story.headType = head;
        }
        pawn.apparel = new Pawn_ApparelTracker(pawn);
        foreach (var item in founder.wear)
        {
            var apparel = new Apparel { def = item.thing, thingIDNumber = pawn.thingIDNumber - pawn.apparel.WornApparel.Count - 1 };
            apparel.SetStuffDirect(item.stuff);
            apparel.InitializeComps();
            pawn.apparel.WornApparel.Add(apparel);
        }
        return pawn;
    }

    private void Render()
    {
        Rand.PushState(kit.order);
        try
        {
            portrait ??= new RenderTexture(384, 384, 24) { useMipMap = false, filterMode = FilterMode.Bilinear };
            if (!portrait.IsCreated()) portrait.Create();
            var pawn = Mannequin();
            pawn.Drawer.renderer.EnsureGraphicsInitialized();
            Find.PawnCacheRenderer.RenderPawn(pawn, portrait, Vector3.zero, 1.04f, 0, Rot4.South, portrait: true);
        }
        finally
        {
            Rand.PopState();
        }
    }

    internal void Draw(Rect rect)
    {
        if (Event.current.type != EventType.Repaint) return;
        if (portrait == null || !portrait.IsCreated()) Render();
        Widgets.DrawBoxSolid(rect, Color.Lerp(new Color(.07f, .09f, .11f), accent, .28f));
        GUI.BeginGroup(rect);
        float w = rect.width, h = rect.height;
        Rect At(float x, float y, float scale)
        {
            float side = h * scale;
            return new Rect(w * x - side / 2, h * y - side / 2, side, side);
        }
        var items = kit.showcase;
        int back = items.FindIndex(d => d.race != null || d.building != null || d.plant != null);
        if (back < 0) back = 0;
        Widgets.ThingIcon(At(.71f, .43f, .68f), items[back]);
        GUI.DrawTexture(At(.33f, .53f, 1.15f), portrait);
        Widgets.ThingIcon(At(.62f, .81f, .36f), items[(back + 1) % 3]);
        Widgets.ThingIcon(At(.85f, .76f, .43f), items[(back + 2) % 3]);
        GUI.EndGroup();
    }

    public void Dispose()
    {
        if (portrait != null) UnityEngine.Object.Destroy(portrait);
        portrait = null;
    }
}
