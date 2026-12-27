using System.Reflection;
using HarmonyLib;

internal static class LongMethods
{
    private enum Choice { First, Last }
    private struct Counter
    {
        public int value;
        public int Increment(int a, int b, int c, int d, int e, int f, int g, int h, int i, int j, int k)
            => value += a + b + c + d + e + f + g + h + i + j + k;
    }

    private static bool Settings(bool a, Choice b, Choice c, bool d, bool e, bool f, bool g, bool h, int count, bool notify)
        => a && b == Choice.Last && c == Choice.First && !d && e && !f && g && !h && count == 64 && notify;

    private static void ByRef(int a, int b, int c, int d, int e, int f, int g, int h, ref int result, out string text)
    {
        result += a + b + c + d + e + f + g + h;
        text = result.ToString();
    }

    private static void Throw(int a, int b, int c, int d, int e, int f, int g, int h, int i, Exception error) => throw error;

    internal static void Check(Assembly mp)
    {
        FastInvokeHandler Handler(Type type, string name)
        {
            var method = AccessTools.Method(type, name);
            var sync = Activator.CreateInstance(mp.GetType("Multiplayer.Client.SyncMethod", true),
                [method.IsStatic ? null : type, null, method, null]);
            return (FastInvokeHandler)AccessTools.Field(sync.GetType(), "methodDelegate").GetValue(sync);
        }

        if (!(bool)Handler(typeof(LongMethods), nameof(Settings))(null, true, Choice.Last, Choice.First, false,
            true, false, true, false, 64, true)) throw new Exception("Ten-parameter static sync method");
        object counter = new Counter { value = 5 };
        var result = Handler(typeof(Counter), nameof(Counter.Increment))(counter, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        if ((int)result != 71 || ((Counter)counter).value != 71) throw new Exception("Boxed receiver");
        object[] args = [1, 2, 3, 4, 5, 6, 7, 8, 9, null];
        Handler(typeof(LongMethods), nameof(ByRef))(null, args);
        if ((int)args[8] != 45 || (string)args[9] != "45") throw new Exception("ref/out writeback");
        var expected = new InvalidOperationException();
        try
        {
            Handler(typeof(LongMethods), nameof(Throw))(null, 1, 2, 3, 4, 5, 6, 7, 8, 9, expected);
            throw new Exception("Exception suppressed");
        }
        catch (InvalidOperationException ex) when (ex == expected) { }
        Console.WriteLine("INVOKER static, struct, ref/out and exception identity");
    }
}
