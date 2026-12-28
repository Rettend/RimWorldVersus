using System;
using System.Collections.Generic;
using System.Linq;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Client;

public sealed record CommsEntry(long sequence, DateTime time, int playerId, string playerName, int factionId,
    bool own, string audience, string text, string pingType, int? mapId, int? x, int? z,
    int? tileId, int? layerId, string thingId, string label);

internal sealed class CommsFeed
{
    private long sequence;
    private readonly Queue<CommsEntry> entries = new();

    internal void Add(CommsEntry entry)
    {
        entries.Enqueue(entry with { sequence = ++sequence });
        if (entries.Count > 200) entries.Dequeue();
    }

    internal long Latest => sequence;
    internal CommsEntry[] After(long after) => after > sequence ? entries.ToArray() : entries.Where(e => e.sequence > after).ToArray();

    internal static string TargetLabel(string label, int x, int z) =>
        string.IsNullOrWhiteSpace(label) ? $"({x}, {z})" : label;

    internal const float WheelWidth = 240f;
    internal static readonly PingType[] Clockwise =
        [PingType.Danger, PingType.OnMyWay, PingType.Trade, PingType.Help, PingType.Attack];

    internal static PingType? Slice(float x, float y)
    {
        if (x * x + y * y < WheelWidth * .17f * WheelWidth * .17f) return null;
        var angle = Math.Atan2(x, -y) * 180 / Math.PI;
        return Clockwise[(int)((angle + 396) % 360 / 72)];
    }
}
