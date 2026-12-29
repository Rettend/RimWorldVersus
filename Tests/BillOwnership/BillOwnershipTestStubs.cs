// Managed UI fixtures only. The production patches are installed with real
// Harmony; no game, synchronization, Unity rendering or simulation is run.
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    readonly struct Rect
    {
        public Rect(float x, float y, float width, float height) { }
    }
    enum TextAnchor { UpperLeft, MiddleCenter }
}

namespace RimWorld
{
    sealed class Faction { }
    sealed class Building_WorkTable : Verse.Building { }
    sealed class BillStack { public object billGiver; }
    sealed class Bill_Production { public BillStack billStack; }

    sealed class ITab_Bills
    {
        public Action Draw = static () => { };
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void FillTab() => Draw();
    }

    class Dialog_BillConfig(Bill_Production source) : Verse.Window
    {
        private readonly Bill_Production bill = source;
        public Action Draw = static () => { };
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void DoWindowContents(UnityEngine.Rect inRect) => Draw();
    }

    class Dialog_Rename<T>(T source) : Verse.Window
    {
        private readonly T renaming = source;
    }
    sealed class Dialog_RenameBill(Bill_Production bill) : Dialog_Rename<Bill_Production>(bill) { }
    static class MessageTypeDefOf { public static readonly object RejectInput = new(); }
}

namespace Verse
{
    class Building { public RimWorld.Faction Faction; }
    sealed class Selector { public object SingleSelectedThing; }
    static class Find { public static readonly Selector Selector = new(); }

    class Window
    {
        public bool Closed;
        public int Draws;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void WindowOnGUI() => Draws++;
        public void Close(bool doCloseSound) => Closed = true;
    }
    sealed class FloatMenuOption(Action callback)
    {
        public Action action = callback;
    }
    sealed class FloatMenu(List<FloatMenuOption> entries) : Window
    {
        private readonly List<FloatMenuOption> options = entries;
        public FloatMenuOption this[int index] => options[index];
    }
    sealed class WindowStack
    {
        public readonly List<Window> Windows = [];
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add(Window window) => Windows.Add(window);
    }
    enum GameFont { Small, Medium }
    static class Text
    {
        public static GameFont Font;
        public static UnityEngine.TextAnchor Anchor;
    }
    static class Widgets
    {
        public static int Labels;
        public static void Label(UnityEngine.Rect rect, string text) => Labels++;
    }
    static class Messages
    {
        public static int Rejections;
        public static void Message(string text, object type, bool historical) => Rejections++;
    }
    static class Translation
    {
        public static string Translate(this string text) => text;
    }
}

namespace Multiplayer.Client.Factions
{
    static class BuildingAccess
    {
        public static RimWorld.Faction Ally;
        public static bool Bills(Verse.Building building, RimWorld.Faction actor) =>
            building.Faction == actor || Ally != null && building.Faction == Ally;
    }
}

namespace Multiplayer.Client
{
    static class Multiplayer
    {
        public static object session = new();
        public static bool InInterface = true;
        public static GameComp GameComp = new();
        public static RimWorld.Faction RealPlayerFaction;
    }
    sealed class GameComp { public bool multifaction = true; }
}
