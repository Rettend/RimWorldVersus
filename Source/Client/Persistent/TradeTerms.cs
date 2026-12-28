using System.Linq;

namespace Multiplayer.Client.Persistent;

internal static class TradeTerms
{
    internal static bool RefreshDue(int now, int last, bool dirty) =>
        last < 0 || now - last >= (dirty ? 60 : 120);

    internal static bool Expired(int now, int idleDeadline, int? waitStarted, int timeout) =>
        now >= idleDeadline || waitStarted.HasValue && now - waitStarted.Value >= timeout;

    internal static bool Matches(int[] offered, int[] current)
    {
        if (offered == null || current == null || current.Length < 2 || offered.Length != current.Length ||
            offered[0] != current[0]) return false;
        if (current[0] == 0) return current.SequenceEqual(offered);
        return current[1] >= offered[1] && current.Skip(2).SequenceEqual(offered.Skip(2));
    }
}
