#nullable enable
using System;
using System.Collections.Generic;

namespace Multiplayer.Client.Factions;

internal sealed class TravelParty<T> where T : class
{
    internal List<T> members = [];
    internal T? Leader => members.Count > 0 ? members[0] : null;

    internal void Leave(T member)
    {
        if (members.Remove(member) && members.Count < 2) members.Clear();
    }

    internal int Pace(Func<T, int> ticks)
    {
        int slowest = 0;
        foreach (var member in members) slowest = Math.Max(slowest, ticks(member));
        return slowest;
    }
}
