using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using Verse;

namespace HarmonyLib
{
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public class HarmonyPatch : Attribute
    {
        public HarmonyPatch(params object[] args) { }
    }
    public static class AccessTools
    {
        public static MethodInfo PropertyGetter(Type type, string name) => type.GetProperty(name)?.GetMethod;
        public static MethodInfo Method(Type type, string name) => type.GetMethod(name);
    }
}

namespace RimWorld
{
    public class Faction(int id)
    {
        public int loadID = id;
        public static Faction OfPlayer;
    }
    public class History
    {
        public Archive archive = new();
        public void ExposeData() { }
    }
    public class Archive
    {
        public List<Letter> letters = new();
        public List<Letter> ArchivablesListForReading => letters;
        public bool Contains(Letter letter) => letters.Contains(letter);
    }
}

namespace Verse
{
    public class Map(int id)
    {
        public int uniqueID = id;
        public int mapTicks;
        public Map AsyncTime() => this;
    }
    public class Maps : List<Map>
    {
        public Map GetById(int id) => Find(m => m.uniqueID == id);
    }
    public class TickManager
    {
        public int ticksGameInt;
        public int TicksGame => ticksGameInt;
        public int worldTicks;
    }
    public class LetterWithTimeout(int id) : Letter(id)
    {
        public int disappearAtTick = -1;
        public int defaults;
        public bool TimeoutActive => disappearAtTick >= 0;
        public bool TimeoutPassed => TimeoutActive && Find.TickManager.TicksGame >= disappearAtTick;
        public bool LastTickBeforeTimeout => TimeoutActive && Find.TickManager.TicksGame + 1 >= disappearAtTick;
        public override bool CanShowInLetterStack => !TimeoutPassed;
        public void StartTimeout(int duration) => disappearAtTick = Find.TickManager.TicksGame + duration;
        public void PostProcessedLabel() { }
    }
    public class Letter(int id)
    {
        public int ID = id;
        public virtual bool CanShowInLetterStack => true;
        public Letter lookTargets => this;
        public void TryHighlight() { }
        public int received;
        public int removed;
        public bool read;
        public int arrivalTick;
        public bool ArchivedOnly => !Find.LetterStack.letters.Contains(this);
        public string GetUniqueLoadID() => "Letter_" + ID;
        public void ExposeData() { }
    }
    public class LetterStack
    {
        public List<Letter> letters = new();
        public List<Letter> letterQueue = new();
        public int mouseoverLetterIndex;
        public List<Letter> LettersListForReading => letters;
        public void RemoveLetter(Letter letter) { letters.Remove(letter); letter.removed++; }
        public void ExposeData() { }
        public void LetterStackUpdate() { }
        public void LetterStackTick() { }
    }
    public class FactionManager
    {
        public Dictionary<int, RimWorld.Faction> factions = new();
        public IEnumerable<RimWorld.Faction> AllFactions => factions.Values.Reverse();
        public RimWorld.Faction GetById(int id) => factions.GetValueOrDefault(id);
    }
    public static class Find
    {
        public static LetterStack LetterStack = new();
        public static TickManager TickManager = new();
        public static Maps Maps = new();
        public static RimWorld.History History;
        public static FactionManager FactionManager = new();
    }
    public enum LoadSaveMode { Inactive, Saving, LoadingVars, ResolvingCrossRefs, PostLoadInit }
    public enum LookMode { Reference }
    public static class Scribe
    {
        public static LoadSaveMode mode;
        public static XElement node;
        public static Dictionary<string, Letter> references = new();
        public static ScribeLoader loader = new();
    }
    public class ScribeLoader
    {
        public XmlNode curXmlParent;
    }
    public static class Scribe_Collections
    {
        public static void Look(ref List<Letter> letters, string name, LookMode mode)
        {
            if (mode != LookMode.Reference) throw new Exception("Letters must remain native archive references.");
            if (Scribe.mode == LoadSaveMode.Saving)
                Scribe.node.Add(new XElement(name, letters.Select(l => new XElement("li", l.GetUniqueLoadID()))));
            if (Scribe.mode == LoadSaveMode.LoadingVars)
                letters = null;
            if (Scribe.mode == LoadSaveMode.ResolvingCrossRefs)
                // Native TakeResolvedRefList creates an empty list even when
                // LoadingVars registered a missing/null field.
                letters = Scribe.node.Element(name)?.Elements("li")
                    .Select(l => Scribe.references.GetValueOrDefault(l.Value)).ToList() ?? new();
        }
    }
    public static class Scribe_Values
    {
        public static void Look(ref int value, string name, int defaultValue)
        {
            if (Scribe.mode == LoadSaveMode.Saving && value != defaultValue)
                Scribe.node.Add(new XElement(name, value));
            if (Scribe.mode == LoadSaveMode.LoadingVars)
                value = (int?)Scribe.node.Element(name) ?? defaultValue;
        }
    }
}

namespace Multiplayer.Client
{
    public class FactionWorldData
    {
        public RimWorld.History history = new();
    }
    public class MultiplayerWorldComp
    {
        public SortedDictionary<int, FactionWorldData> factionData = new();
        public RimWorld.Faction spectatorFaction;
    }
    public class MultiplayerGame
    {
        public void ChangeRealPlayerFaction(RimWorld.Faction faction, bool regenMapDrawers = true) { }
    }
    public class MultiplayerGameComp
    {
        public bool multifaction = true;
        public bool asyncTime = true;
    }
    public static class Multiplayer
    {
        public static object Client = new();
        public static bool InInterface, ShouldSync, ExecutingCmds;
        public static Map MapContext;
        public static TickManager AsyncWorldTime => Find.TickManager;
        public static MultiplayerGame game = new();
        public static MultiplayerGameComp GameComp = new();
        public static MultiplayerWorldComp WorldComp = new();
        public static RimWorld.Faction RealPlayerFaction;
    }
}

namespace Multiplayer.Client.Patches
{
    static class IsDrawingGrowthMomentDialog { public static bool isDrawing => false; }
    static class CloseDialogsForExpiredLetters
    {
        public static bool ApplyDefault(LetterWithTimeout letter) { letter.defaults++; return true; }
    }
}

namespace Multiplayer.Client.Factions
{
    static class PlayerRelations
    {
        public static bool Participating(RimWorld.Faction faction) => faction != Multiplayer.WorldComp.spectatorFaction;
    }
    public static class FactionExtensions
    {
        public static Stack<(RimWorld.Faction, RimWorld.History)> contexts = new();
        public static void PushFaction(this Map map, RimWorld.Faction faction, bool force)
        {
            contexts.Push((RimWorld.Faction.OfPlayer, Find.History));
            RimWorld.Faction.OfPlayer = faction;
            Find.History = Multiplayer.WorldComp.factionData[faction.loadID].history;
            FactionLetterStack.SetHistory(Find.History);
        }
        public static void PopFaction(this Map map) => PopFaction();
        public static void PopFaction()
        {
            (RimWorld.Faction.OfPlayer, Find.History) = contexts.Pop();
            FactionLetterStack.SetHistory(Find.History);
        }
    }
}
