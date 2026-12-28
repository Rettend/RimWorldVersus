using System.Reflection;
using Multiplayer.Common.Networking.Packet;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class MintMinimap
{
    private static Texture2D ring;

    internal static ModPatches Resolve(Assembly assembly)
    {
        const string root = "DubsMintMinimap.";
        var plan = new ModPatches(assembly, typeof(MintMinimap));
        plan.Add(root + "MainTabWindow_MiniMap", "DrawPings", "Void(Rect)", postfix: nameof(Draw));
        plan.Add(root + "MapPingTool", "bint", "static Void(IntVec3,Int32)", prefix: nameof(Send));
        return plan;
    }

    private static void Draw(Rect __0)
    {
        if (!Comms.Live) return;
        var map = Find.CurrentMap;
        ring ??= ContentFinder<Texture2D>.Get("MMinimap/UI/PingBase");
        foreach (var ping in Multiplayer.session.locationPings.pings)
            if (ping.mapId == map.uniqueID && ping.PlayerInfo is { } player)
                ping.DrawMinimap(new Vector2(ping.mapLoc.x / map.Size.x * __0.width,
                    (1f - ping.mapLoc.z / map.Size.z) * __0.height), player.color, ring);
    }

    private static bool Send(IntVec3 __0, int __1)
    {
        if (Multiplayer.Client == null) return true;
        Comms.SendPing(nameof(PingType.Look), false, __1, __0.x, __0.z);
        return false;
    }
}
