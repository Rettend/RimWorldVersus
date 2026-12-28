namespace Multiplayer.Client;

internal enum PingRelease { Wait, Cancel, Everyone, Allies }

internal static class PingInput
{
    internal static PingRelease Decide(bool keypad, bool held, bool released, bool insertHeld, bool insertReleased,
        bool recentShift, bool dragged)
    {
        if (dragged) return PingRelease.Cancel;
        if (keypad && insertReleased)
            return held || released ? PingRelease.Cancel : PingRelease.Allies;
        if (keypad && insertHeld) return held || released ? PingRelease.Cancel : PingRelease.Wait;
        if (!released) return held ? PingRelease.Wait : PingRelease.Cancel;
        if (held) return PingRelease.Cancel;
        return recentShift ? PingRelease.Allies : PingRelease.Everyone;
    }

    internal static bool RecentShift(float now, float lastShift) => now - lastShift <= .25f;

    internal static bool AllowStart(bool mouse, bool editing, bool overWindow) => !overWindow && (mouse || !editing);

    internal static bool FillBackslash(bool migrated, bool empty, bool taken) => !migrated && empty && !taken;
}