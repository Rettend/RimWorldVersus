using System.Collections.Generic;

namespace Multiplayer.Client.Persistent;

internal static class TransferPlan
{
    internal static int SharedCapacity<T>(List<T> before, List<T> after, System.Func<T, int> available) where T : class
    {
        int count = 0;
        for (int i = 0; i < before.Count && i < after.Count && before[i] == after[i]; ++i)
        {
            int amount = available(after[i]);
            if (amount <= 0) break;
            if (amount >= int.MaxValue - count) return int.MaxValue;
            count += amount;
        }
        return count;
    }

    // Each pair names a stack and the quantity taken from it, in vanilla transfer order.
    internal static bool Match(int[] request, IEnumerable<(int id, int available, int row)> stock, int[] counts)
    {
        if (request == null || request.Length % 2 != 0) return false;
        var wanted = new Dictionary<int, int>();
        for (int i = 0; i < request.Length; i += 2)
            if (request[i + 1] <= 0 || !wanted.TryAdd(request[i], request[i + 1])) return false;

        var seen = new HashSet<int>();
        var finished = new bool[counts.Length];
        foreach (var (id, available, row) in stock)
        {
            if (available <= 0 || !seen.Add(id)) return false;
            if (!wanted.TryGetValue(id, out var amount))
            {
                finished[row] = true;
                continue;
            }

            if (finished[row] || amount > available || counts[row] > int.MaxValue - amount) return false;
            counts[row] += amount;
            finished[row] = amount < available;
            wanted.Remove(id);
        }
        return wanted.Count == 0;
    }
}
