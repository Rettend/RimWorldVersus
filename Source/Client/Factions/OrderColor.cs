using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

internal static class OrderColor
{
    private static readonly Dictionary<(Material, Color32), Material> tinted = new();

    internal static Color Readable(Color color, float alpha)
    {
        var result = Color.Lerp(color, Color.white, 0.22f);
        result.a = alpha;
        return result;
    }

    internal static Material Tint(Material source, Color owner)
    {
        var key = (source, (Color32)owner);
        if (tinted.TryGetValue(key, out var material)) return material;
        if (!MaterialPool.TryGetRequestForMat(source, out var request))
            request = new MaterialRequest(source.mainTexture, source.shader, source.color);
        request.color = Readable(owner, request.color.a);
        return tinted[key] = MaterialPool.MatFrom(request);
    }
}
