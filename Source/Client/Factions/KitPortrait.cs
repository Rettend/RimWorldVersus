using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal sealed class KitPortrait(ColonyKitDef kit) : IDisposable
{
    private static Texture2D glow, hole;

    internal readonly Color accent = new Color32(Convert.ToByte(kit.accent.Substring(0, 2), 16),
        Convert.ToByte(kit.accent.Substring(2, 2), 16), Convert.ToByte(kit.accent.Substring(4, 2), 16), 255);
    private readonly RenderTexture[] founders = new RenderTexture[kit.founders.Count];
    private readonly Dictionary<KitLayer, RenderTexture> heroes = new();
    private RenderTexture picture;
    private Vector2Int size;
    private bool broken;

    // Asks for a size while drawing. Prepare paints it outside of OnGUI, where nothing clips.
    internal void Draw(Rect rect)
    {
        size = new Vector2Int(Mathf.CeilToInt(rect.width * Prefs.UIScale), Mathf.CeilToInt(rect.height * Prefs.UIScale));
        if (picture != null && picture.IsCreated()) GUI.DrawTexture(rect, picture, ScaleMode.StretchToFill, false);
        else Widgets.DrawBoxSolid(rect, new Color(.05f, .06f, .07f));
    }

    internal void DrawFounder(Rect rect, int index, bool head = false)
    {
        var texture = founders[index];
        if (texture != null && texture.IsCreated())
            GUI.DrawTextureWithTexCoords(rect, texture, head ? new Rect(.29f, .48f, .42f, .42f) : new Rect(.15f, .24f, .7f, .7f));
    }

    internal void Prepare()
    {
        if (broken) return;
        try
        {
            if (size.x > 0 && (picture == null || !picture.IsCreated() || picture.width != size.x || picture.height != size.y)) Paint();
            for (int i = 0; i < founders.Length; i++)
                if (founders[i] == null || !founders[i].IsCreated())
                {
                    Release(ref founders[i]);
                    founders[i] = Render(i, 256, Rot4.South, null);
                }
        }
        catch (Exception e)
        {
            broken = true;
            Log.Error($"Could not draw the pictures of {kit.label}: {e}");
        }
    }

    public void Dispose()
    {
        Release(ref picture);
        for (int i = 0; i < founders.Length; i++) Release(ref founders[i]);
    }

    private static void Release(ref RenderTexture texture)
    {
        if (texture != null) UnityEngine.Object.Destroy(texture);
        texture = null;
    }

    private static RenderTexture Target(int width, int height)
    {
        var texture = new RenderTexture(width, height, 24) { useMipMap = false, filterMode = FilterMode.Bilinear };
        texture.Create();
        return texture;
    }

    // Build only the render data. ThingMaker, SetXenotype and AddGene all allocate game IDs.
    private Pawn Mannequin(int index, string gear)
    {
        var founder = kit.founders[index];
        var look = founder.look;
        var pawn = new Pawn
        {
            def = ThingDefOf.Human, kindDef = PawnKindDefOf.Colonist, gender = look.gender,
            thingIDNumber = -1000000 - kit.order * 100 - index * 20, nameInt = new NameSingle(founder.label)
        };
        pawn.ageTracker = new Pawn_AgeTracker(pawn)
        {
            ageBiologicalTicksInt = 30L * 3600000, cachedLifeStageIndex = pawn.RaceProps.lifeStageAges.Count - 1
        };
        pawn.health = new Pawn_HealthTracker(pawn);
        pawn.story = new Pawn_StoryTracker(pawn)
        {
            bodyType = look.body, hairDef = look.hair, hairColor = look.hairColor, skinColorBase = look.skinColor,
            headType = look.head ?? DefDatabase<HeadTypeDef>.GetNamed(pawn.gender + "_AverageNormal")
        };
        pawn.style = new Pawn_StyleTracker(pawn) { beardDef = look.beard ?? BeardDefOf.NoBeard };
        pawn.genes = new Pawn_GeneTracker(pawn) { xenotype = founder.xenotype ?? XenotypeDefOf.Baseliner };
        foreach (var gene in (founder.xenotype?.AllGenes ?? new List<GeneDef>()).Concat(founder.xenogenes))
        {
            pawn.genes.endogenes.Add(new Gene { def = gene, pawn = pawn });
            if (gene.fur != null) pawn.story.furDef = gene.fur;
            if (gene.skinColorOverride.HasValue) pawn.story.skinColorOverride = gene.skinColorOverride;
            if (gene.hairColorOverride.HasValue) pawn.story.hairColor = gene.hairColorOverride.Value;
            if (gene.skinIsHairColor) pawn.story.skinColorOverride = look.hairColor;
            var head = gene.forcedHeadTypes?.FirstOrDefault(h => h.gender == pawn.gender || h.gender == Gender.None);
            if (head != null && look.head == null) pawn.story.headType = head;
        }
        pawn.apparel = new Pawn_ApparelTracker(pawn);
        var extra = gear?.Split(',').Select(name => kit.supplies.Concat(kit.founders.SelectMany(f => f.wear)).First(s => s.thing.defName == name));
        foreach (var item in founder.wear.Concat(extra ?? Enumerable.Empty<KitThing>()))
        {
            var apparel = new Apparel { def = item.thing, thingIDNumber = pawn.thingIDNumber - pawn.apparel.WornApparel.Count - 1 };
            apparel.SetStuffDirect(item.stuff);
            apparel.InitializeComps();
            if (item.stuff != null && item.stuff.stuffProps.categories.Contains(StuffCategoryDefOf.Fabric)) apparel.SetColor(kit.dye);
            else if (item.thing.colorGenerator != null) apparel.SetColor(Color.Lerp(kit.dye, new Color(.36f, .38f, .38f), .75f));
            pawn.apparel.WornApparel.Add(apparel);
        }
        pawn.apparel.SortWornApparelIntoDrawOrder();
        return pawn;
    }

    private RenderTexture Render(int index, int size, Rot4 rot, string gear)
    {
        RenderTexture texture = null;
        Rand.PushState(kit.order + index);
        try
        {
            texture = Target(size, size);
            var pawn = Mannequin(index, gear);
            pawn.Drawer.renderer.EnsureGraphicsInitialized();
            Find.PawnCacheRenderer.RenderPawn(pawn, texture, Vector3.zero, 1, 0, rot, portrait: true);
            return texture;
        }
        catch
        {
            Release(ref texture);
            throw;
        }
        finally
        {
            Rand.PopState();
        }
    }

    private void Paint()
    {
        Release(ref picture);
        picture = Target(size.x, size.y);
        GameObject holder = null;
        try
        {
            foreach (var layer in kit.scene.Where(l => l.pawn >= 0)) heroes[layer] = Render(layer.pawn, 512, layer.rot, layer.gear);
            holder = new GameObject("KitCamera", typeof(Camera));
            holder.SetActive(false);
            var camera = holder.GetComponent<Camera>();
            camera.transform.position = new Vector3(size.x / 2f, 90, -size.y / 2f);
            camera.transform.rotation = Quaternion.Euler(90, 0, 0);
            camera.orthographic = true;
            camera.orthographicSize = size.y / 2f;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.Color;
            camera.backgroundColor = Color.black;
            camera.nearClipPlane = 1;
            camera.farClipPlane = 100;
            camera.targetTexture = picture;
            OnPostRenderHook.HookOnce(camera, () =>
            {
                foreach (var layer in kit.scene) Paint(layer);
            });
            camera.Render();
            camera.targetTexture = null;
        }
        finally
        {
            if (holder != null) UnityEngine.Object.Destroy(holder);
            foreach (var used in scratch) UnityEngine.Object.Destroy(used);
            scratch.Clear();
            foreach (var hero in heroes.Values) UnityEngine.Object.Destroy(hero);
            heroes.Clear();
            depth = 0;
        }
    }

    // Scene units are x from the middle and y up from the bottom. Small pictures shrink the scene to keep it above the name.
    private float Full => Mathf.Min(size.x / (kit.Open ? 56f : 100f), size.y / 150f);
    private float Scale => Mathf.Clamp((size.y - 85 * Prefs.UIScale) / 114, Full * .87f, Full);
    private Vector2 At(float x, float y) => new(size.x / 2f + x * Scale,
        size.y - y * Scale - (size.y - 150 * Scale) * (Scale < Full ? .8f : .35f));

    private void Paint(KitLayer layer)
    {
        var at = At(layer.x, layer.y);
        var whole = new Rect(0, 0, size.x, size.y);
        var color = layer.color * layer.bright;
        color.a = layer.alpha;
        float side = layer.size * Scale;
        if (layer.pawn >= 0)
        {
            Cast(heroes[layer], at, new Vector2(side, side), layer);
            Sprite(heroes[layer], at, new Vector2(side, side), color);
            return;
        }
        if (layer.terrain != null)
        {
            var terrain = DefDatabase<TerrainDef>.GetNamedSilentFail(layer.terrain);
            if (terrain == null) return;
            var area = layer.height > 0 ? new Rect(at.x - side / 2, at.y - layer.height * Scale / 2, side, layer.height * Scale) : whole;
            float tile = layer.tile * Scale;
            for (float x = area.x; x < area.xMax; x += tile)
            {
                for (float y = area.yMax; y > area.y; y -= tile)
                {
                    float wide = Mathf.Min(tile, area.xMax - x), high = Mathf.Min(tile, y - area.y);
                    Sprite(terrain.graphic.MatSingle.mainTexture, new Vector2(x + wide / 2, y - high / 2), new Vector2(wide, high),
                        color * terrain.DrawColor, uv: new Rect(0, 0, wide / tile, high / tile));
                }
            }
            return;
        }
        if (layer.walls != null)
        {
            Walls(layer, at, side, color);
            return;
        }
        switch (layer.light)
        {
            case "glow":
                Sprite(glow ??= Radial(false), at, new Vector2(side, layer.height > 0 ? layer.height * Scale : side), color, additive: true);
                return;
            case "shadow":
                Sprite(glow ??= Radial(false), at, new Vector2(side, layer.height > 0 ? layer.height * Scale : side), color);
                return;
            case "dark":
                float tall = layer.height > 0 ? layer.height * Scale : side;
                Sprite(hole ??= Radial(true), whole.center, whole.size, color, uv: new Rect(.5f - at.x / side,
                    .5f - (size.y - at.y) / tall, size.x / side, size.y / tall));
                return;
            case "tint":
                Sprite(BaseContent.WhiteTex, whole.center, whole.size, color);
                return;
        }

        Texture texture;
        var shape = Vector2.one;
        if (layer.tex != null)
        {
            texture = ContentFinder<Texture2D>.Get(layer.tex, false);
            if (texture == null) return;
            shape.y = (float)texture.height / texture.width;
        }
        else
        {
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(layer.thing);
            if (def?.graphicData == null) return;
            var graphic = def.graphicData.Graphic;
            if (graphic is Graphic_StackCount stack) graphic = stack.SubGraphicForStackCount(layer.count, def);
            else if (graphic is Graphic_Collection set) graphic = set.subGraphics[layer.count % set.subGraphics.Length];
            texture = graphic.MatAt(layer.rot).mainTexture;
            color = def.graphicData.color * color;
            if (layer.stuff != null) color *= def.GetColorForStuff(DefDatabase<ThingDef>.GetNamed(layer.stuff));
            var draw = def.race == null ? def.graphicData.drawSize : Vector2.one;
            if (layer.rot.IsHorizontal) draw = draw.Rotated();
            shape.y = draw.y / draw.x;
        }
        var extent = new Vector2(side, side * shape.y);
        if (layer.shadow > 0)
        {
            if (layer.standing) Cast(texture, at, extent, layer);
            else
                for (int i = 1; i <= 3; i++)
                    Sprite(texture, at + new Vector2(.5f, .7f) * i * Scale, extent, new Color(0, 0, 0, .16f * layer.shadow), layer.angle, layer.flip);
        }
        Sprite(texture, at, extent, color, layer.angle, layer.flip, additive: layer.light == "add");
    }

    // Lays the sprite's outline on the ground, away from the light.
    private void Cast(Texture texture, Vector2 at, Vector2 extent, KitLayer layer)
    {
        if (layer.shadow <= 0) return;
        float foot = at.y + extent.y * (.5f - layer.foot);
        Sprite(glow ??= Radial(false), new Vector2(at.x, foot - 1 * Scale), new Vector2(extent.x * .62f, extent.x * .2f), new Color(0, 0, 0, .8f * layer.shadow));
        for (int i = -1; i <= 1; i++)
            Sprite(texture, at, extent, new Color(0, 0, 0, .2f * layer.shadow), layer.angle, layer.flip,
                lay: point => new Vector2(point.x + (foot - point.y) * (kit.sun.x + i * .025f), foot + (point.y - foot) * kit.sun.y));
    }

    private void Walls(KitLayer layer, Vector2 at, float cell, Color color)
    {
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(layer.thing);
        if (def?.graphicData == null) return;
        var stuff = layer.stuff == null ? null : DefDatabase<ThingDef>.GetNamed(layer.stuff);
        var graphic = def.graphicData.Graphic;
        if (graphic is Graphic_Appearances styles) graphic = styles.SubGraphicFor(stuff);
        if (graphic is Graphic_Linked linked) graphic = linked.subGraphic;
        color *= stuff == null ? def.graphicData.color : def.GetColorForStuff(stuff);
        var atlas = graphic.MatSingle.mainTexture;
        var rows = layer.walls.Split('|');
        int across = rows[0].Length;
        bool Wall(int x, int y) => y < rows.Length && rows[Mathf.Max(y, 0)][Mathf.Clamp(x, 0, across - 1)] == '#';
        Vector2 Middle(float x, float y) => at + new Vector2((x - (across - 1) / 2f) * cell, y * cell);
        for (int y = -3; y < rows.Length; y++)
        {
            for (int x = -3; x < across + 3; x++)
            {
                if (!Wall(x, y)) continue;
                int links = (Wall(x, y - 1) ? 1 : 0) + (Wall(x + 1, y) ? 2 : 0) + (Wall(x, y + 1) ? 4 : 0) + (Wall(x - 1, y) ? 8 : 0);
                Sprite(atlas, Middle(x, y), new Vector2(cell, cell) * 1.005f, color,
                    uv: new Rect(links % 4 * .25f + 1 / 32f, links / 4 * .25f + 1 / 32f, .1875f, .1875f));
            }
        }
        for (int y = -4; y < rows.Length; y++)
            for (int x = -4; x < across + 3; x++)
                if (Wall(x, y) && Wall(x + 1, y) && Wall(x, y + 1) && Wall(x + 1, y + 1))
                    Sprite(atlas, Middle(x + .5f, y + .5f), new Vector2(cell, cell) * .5f, color, uv: new Rect(.875f, .875f, 0, 0));
    }

    private readonly List<UnityEngine.Object> scratch = new();
    private float depth;

    private void Sprite(Texture texture, Vector2 at, Vector2 extent, Color color, float angle = 0, bool flip = false,
        Rect? uv = null, bool additive = false, Func<Vector2, Vector2> lay = null)
    {
        var part = uv ?? new Rect(0, 0, 1, 1);
        if (flip) part = new Rect(part.xMax, part.y, -part.width, part.height);
        float cos = Mathf.Cos(angle * Mathf.Deg2Rad), sin = Mathf.Sin(angle * Mathf.Deg2Rad);
        depth += .01f;
        Vector3 Corner(float x, float y)
        {
            x *= extent.x;
            y *= extent.y;
            var point = at + new Vector2(x * cos - y * sin, x * sin + y * cos);
            if (lay != null) point = lay(point);
            return new Vector3(point.x, depth, -point.y);
        }
        var mesh = new Mesh
        {
            vertices = new[] { Corner(-.5f, .5f), Corner(-.5f, -.5f), Corner(.5f, -.5f), Corner(.5f, .5f) },
            uv = new[] { part.min, new Vector2(part.xMin, part.yMax), part.max, new Vector2(part.xMax, part.yMin) },
            triangles = new[] { 0, 1, 2, 0, 2, 3 }
        };
        var material = new Material(additive ? ShaderDatabase.MoteGlow : ShaderDatabase.Transparent)
        {
            mainTexture = texture, color = color
        };
        scratch.Add(mesh);
        scratch.Add(material);
        material.SetPass(0);
        Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
    }

    private static Texture2D Radial(bool inverted)
    {
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "KitLight" };
        var pixels = new Color[size * size];
        for (int i = 0; i < pixels.Length; i++)
        {
            float x = (i % size + .5f) / size * 2 - 1, y = (i / size + .5f) / size * 2 - 1;
            float near = Mathf.Clamp01(1 - Mathf.Sqrt(x * x + y * y));
            near = near * near * (3 - 2 * near);
            pixels[i] = new Color(1, 1, 1, inverted ? 1 - near : near);
        }
        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }
}
