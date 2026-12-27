using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Object = UnityEngine.Object;

namespace Multiplayer.Client.Factions;

// Presentation only. Participation follows the same saved starts and present
// pawns as the faction sidebar; it never changes a settlement's real faction.
static class SharedSettlementPresentation
{
    static World cachedWorld;
    static int refreshedFrame = -1;
    static Dictionary<Settlement, SharedSettlementAppearance> appearances = new();
    static Dictionary<Settlement, SharedSettlementAppearance> nextAppearances = new();
    static readonly List<Faction> playerFactions = new();
    static readonly List<Faction> participants = new();

    internal static void Refresh()
    {
        if (!UnityData.IsInMainThread)
            return;

        var world = Find.World;
        if (cachedWorld != world)
        {
            Clear();
            cachedWorld = world;
        }
        if (refreshedFrame == Time.frameCount)
            return;
        refreshedFrame = Time.frameCount;

        bool active = world != null && Multiplayer.Client != null && Multiplayer.game?.gameComp?.multifaction == true &&
            Current.ProgramState == ProgramState.Playing && Find.Maps != null;
        if (!active && appearances.Count == 0)
            return;

        // Recheck live membership rather than caching by tick: visitors can
        // spawn, leave or change faction while paused, as can saved starts and
        // faction colors. Reuse the scratch storage on unchanged frames.
        nextAppearances.Clear();
        if (active)
        {
            // Never order by OfPlayer, client identity, faction name or relation.
            // Both clients retain the same left-to-right segments after rejoin.
            RefreshPlayerFactions();

            foreach (var map in Find.Maps)
            {
                if (map.Parent is not Settlement settlement || settlement.Faction?.IsPlayer != true)
                    continue;

                participants.Clear();
                foreach (var faction in playerFactions)
                    if (SharedMapFactionArrival.IsFactionMap(faction, map))
                        participants.Add(faction);
                if (participants.Count < 2)
                    continue;

                if (appearances.TryGetValue(settlement, out var appearance) && appearance.Matches(participants))
                    nextAppearances.Add(settlement, appearance);
                else
                    nextAppearances.Add(settlement, new SharedSettlementAppearance(participants));
            }
        }

        bool changed = false;
        foreach (var pair in appearances)
        {
            if (!nextAppearances.TryGetValue(pair.Key, out var retained) || retained != pair.Value)
            {
                pair.Value.Dispose();
                changed = true;
            }
        }
        changed |= nextAppearances.Count != appearances.Count;
        (appearances, nextAppearances) = (nextAppearances, appearances);
        nextAppearances.Clear();

        // Settlements are printed into a static world mesh. Updating only the
        // expanded GUI texture would leave the close-zoom icon in its old color.
        if (changed)
            world?.renderer.Notify_StaticWorldObjectPosChanged();
    }

    static void RefreshPlayerFactions()
    {
        var allFactions = Find.FactionManager.AllFactionsListForReading;
        for (int i = playerFactions.Count - 1; i >= 0; i--)
        {
            var faction = playerFactions[i];
            if (!Eligible(faction) || !allFactions.Contains(faction))
                playerFactions.RemoveAt(i);
        }
        foreach (var faction in allFactions)
        {
            if (!Eligible(faction) || playerFactions.Contains(faction))
                continue;

            // IDs are stable for a world's lifetime. Keep the existing order
            // and insert only new participants, without per-frame sort helpers.
            int index = playerFactions.Count;
            while (index > 0 && playerFactions[index - 1].loadID > faction.loadID)
                index--;
            playerFactions.Insert(index, faction);
        }
    }

    static bool Eligible(Faction faction) =>
        faction.IsPlayer && !faction.defeated && faction != Multiplayer.WorldComp.spectatorFaction;

    internal static bool TryGet(WorldObject worldObject, out SharedSettlementAppearance appearance)
    {
        appearance = null;
        if (worldObject is not Settlement settlement || !UnityData.IsInMainThread)
            return false;
        Refresh();
        return appearances.TryGetValue(settlement, out appearance);
    }

    internal static string InspectString(Settlement settlement, string text)
    {
        var faction = settlement.Faction;
        if (faction == Faction.OfPlayer || !TryGet(settlement, out _)) return text;

        var relation = "\n" + faction.PlayerRelationKind.GetLabelCap();
        if (!faction.Hidden) relation += " (" + faction.PlayerGoodwill.ToStringWithSign() + ")";
        int start = text.LastIndexOf(relation, StringComparison.Ordinal);
        if (start < 0) return text;
        int end = start + relation.Length;
        return end == text.Length || text[end] == '\n' ? text.Remove(start, relation.Length) : text;
    }

    internal static void Clear()
    {
        foreach (var appearance in appearances.Values)
            appearance.Dispose();
        appearances.Clear();
        nextAppearances.Clear();
        playerFactions.Clear();
        participants.Clear();
        cachedWorld = null;
        refreshedFrame = -1;
    }
}

sealed class SharedSettlementAppearance : IDisposable
{
    readonly Faction[] factions;
    readonly Color32[] colors;
    Material sourceMaterial;
    Material material;
    Texture2D materialTexture;
    Texture2D sourceIcon;
    Texture2D icon;
    bool materialFailed;
    bool iconFailed;

    internal SharedSettlementAppearance(List<Faction> factions)
    {
        this.factions = factions.ToArray();
        colors = factions.Select(f => (Color32)f.Color).ToArray();
    }

    internal bool HasIcon => icon != null;

    internal string FactionLine => "Factions".Translate() + ": " + string.Join(", ", factions.Select(f => f.Name));

    internal bool Matches(List<Faction> other)
    {
        if (other.Count != factions.Length)
            return false;
        for (int i = 0; i < factions.Length; i++)
        {
            if (factions[i] != other[i])
                return false;
            // This Unity version has no typed Color32.Equals overload; calling
            // Equals would box colors on every unchanged settlement frame.
            var color = (Color32)other[i].Color;
            if (colors[i].r != color.r || colors[i].g != color.g || colors[i].b != color.b || colors[i].a != color.a)
                return false;
        }
        return true;
    }

    internal Material GetMaterial(Material source)
    {
        if (sourceMaterial != source)
        {
            Object.Destroy(material);
            Object.Destroy(materialTexture);
            material = null;
            materialTexture = null;
            materialFailed = false;
            sourceMaterial = source;
        }
        if (material == null && !materialFailed && source?.mainTexture is Texture2D texture)
        {
            try
            {
                materialTexture = SplitTexture(texture);
                // Do not alter the vanilla cached/pooled material or add our
                // disposable generated textures to the global MaterialPool.
                material = new Material(source)
                {
                    mainTexture = materialTexture,
                    color = Color.white
                };
            }
            catch (Exception exception)
            {
                materialFailed = true;
                ReportFailure(exception);
            }
        }
        return material != null ? material : source;
    }

    internal Texture2D GetIcon(Texture2D source)
    {
        if (sourceIcon != source)
        {
            Object.Destroy(icon);
            icon = null;
            iconFailed = false;
            sourceIcon = source;
        }
        if (icon == null && !iconFailed && source != null)
        {
            try { icon = SplitTexture(source); }
            catch (Exception exception)
            {
                iconFailed = true;
                ReportFailure(exception);
            }
        }
        return icon != null ? icon : source;
    }

    Texture2D SplitTexture(Texture2D source)
    {
        bool mipmaps = source.mipmapCount > 1;
        var result = new Texture2D(source.width, source.height, TextureFormat.RGBA32, mipmaps)
        {
            name = "MultiplayerSharedSettlement_" + source.name,
            filterMode = source.filterMode,
            wrapMode = TextureWrapMode.Clamp
        };
        try
        {
            Color32[] pixels;
            if (source.isReadable)
                pixels = source.GetPixels32();
            else
            {
                // ContentFinder textures need not be CPU-readable. Copy only
                // into our own texture, restoring the active render target.
                var previous = RenderTexture.active;
                var temporary = RenderTexture.GetTemporary(source.width, source.height, 0);
                try
                {
                    Graphics.Blit(source, temporary);
                    RenderTexture.active = temporary;
                    result.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
                    pixels = result.GetPixels32();
                }
                finally
                {
                    RenderTexture.active = previous;
                    RenderTexture.ReleaseTemporary(temporary);
                }
            }

            // Ignore transparent padding when dividing the original silhouette.
            // Two factions split down the middle; more get ordered vertical bands.
            int left = source.width - 1;
            int right = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a == 0)
                    continue;
                left = Math.Min(left, i % source.width);
                right = Math.Max(right, i % source.width);
            }
            int width = Math.Max(1, right - left + 1);
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a == 0)
                    continue;
                int segment = Math.Min(colors.Length - 1, (i % source.width - left) * colors.Length / width);
                var tint = colors[segment];
                var pixel = pixels[i];
                pixels[i] = new Color32((byte)(pixel.r * tint.r / 255), (byte)(pixel.g * tint.g / 255),
                    (byte)(pixel.b * tint.b / 255), (byte)(pixel.a * tint.a / 255));
            }
            result.SetPixels32(pixels);
            result.Apply(mipmaps, true);
            return result;
        }
        catch
        {
            Object.Destroy(result);
            throw;
        }
    }

    static void ReportFailure(Exception exception) =>
        Log.WarningOnce($"Multiplayer could not draw shared settlement colors; using the original icon. {exception}", 1957036411);

    public void Dispose()
    {
        var oldMaterial = material;
        var oldTexture = materialTexture;
        var oldIcon = icon;
        material = null;
        materialTexture = null;
        icon = null;
        void DestroyResources()
        {
            Object.Destroy(oldMaterial);
            Object.Destroy(oldTexture);
            Object.Destroy(oldIcon);
        }
        // Multiplayer also clears the old world inside asynchronous load events.
        if (UnityData.IsInMainThread)
            DestroyResources();
        else
            OnMainThread.Enqueue(DestroyResources);
    }
}
