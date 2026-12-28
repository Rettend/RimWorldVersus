using System;
using System.Collections.Generic;
using System.Linq;

namespace Multiplayer.Common;

public static class CommsPolicy
{
    public const int MaxFactions = 32;

    public static bool Valid(int[] factions) => factions is { Length: <= MaxFactions } &&
        factions.All(id => id >= 0) && factions.Distinct().Count() == factions.Length;

    public static bool ValidText(string text) => !string.IsNullOrWhiteSpace(text) &&
        text.Length <= ServerPlayingState.MaxChatMsgLength && !text.Any(char.IsControl);
}

public sealed class CommsLimit(int capacity = 5)
{
    private readonly Queue<long> recent = new();

    public bool Admit(long now)
    {
        while (recent.Count > 0 && now - recent.Peek() >= 5000)
            recent.Dequeue();
        if (recent.Count >= capacity) return false;
        recent.Enqueue(now);
        return true;
    }
}
