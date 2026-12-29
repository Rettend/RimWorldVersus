// Minimal managed fixtures for linked production UI code. These do not execute
// Unity graphics, native RimWorld loops, Harmony patches or synchronized commands.
#pragma warning disable CS0649, CS9113 // Fixtures intentionally leave unused native fields and arguments at their defaults.
using System.Reflection;
using System.Reflection.Emit;

namespace HarmonyLib
{
    enum MethodType { Getter }
    [AttributeUsage(AttributeTargets.Class)]
    sealed class HarmonyPatch : Attribute
    {
        public HarmonyPatch() { }
        public HarmonyPatch(Type type, string method, params Type[] arguments) { }
        public HarmonyPatch(Type type, string method, MethodType methodType) { }
    }
    [AttributeUsage(AttributeTargets.Method)]
    sealed class HarmonyPriority(int priority) : Attribute { }
    static class AccessTools
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        public static MethodInfo Method(Type type, string name, Type[] arguments = null) => arguments == null
            ? type.GetMethod(name, Flags) : type.GetMethod(name, Flags, null, arguments, null);
        public static MethodInfo DeclaredMethod(Type type, string name) => Method(type, name);
        public static MethodInfo PropertyGetter(Type type, string name) => type.GetProperty(name, Flags).GetGetMethod(true);
        public static FieldInfo Field(Type type, string name) => type.GetField(name, Flags);
        public static MethodInfo EnumeratorMoveNext(MethodInfo method) => method;
    }
    sealed class CodeInstruction(OpCode opcode, object operand = null)
    {
        public OpCode opcode = opcode;
        public object operand = operand;
        public bool Calls(MethodInfo method) => (opcode == OpCodes.Call || opcode == OpCodes.Callvirt) && Equals(operand, method);
        public bool LoadsField(FieldInfo field) => opcode == OpCodes.Ldfld && Equals(operand, field);
    }
}

namespace UnityEngine
{
    class Object
    {
        public bool Destroyed;
        public static void Destroy(Object value) { if (value != null) value.Destroyed = true; }
    }
    struct Color(float r, float g, float b, float a = 1)
    {
        public float r = r, g = g, b = b, a = a;
        public static Color white => new(1, 1, 1);
        public static implicit operator Color32(Color c) => new((byte)(c.r * 255), (byte)(c.g * 255), (byte)(c.b * 255), (byte)(c.a * 255));
    }
    // Match the installed Unity API: Color32 has no typed Equals overload.
    struct Color32(byte r, byte g, byte b, byte a)
    {
        public byte r = r, g = g, b = b, a = a;
    }
    class Texture : Object { }
    enum TextureFormat { RGBA32 }
    enum TextureWrapMode { Clamp }
    sealed class Texture2D(int width, int height, TextureFormat format, bool mipmaps) : Texture
    {
        public int width = width, height = height;
        public int mipmapCount => 1;
        public bool isReadable => true;
        public string name = "fixture";
        public int filterMode;
        public TextureWrapMode wrapMode;
        public Color32[] GetPixels32() => Enumerable.Repeat(new Color32(255, 255, 255, 255), width * height).ToArray();
        public void ReadPixels(Rect rect, int x, int y) { }
        public void SetPixels32(Color32[] pixels) { }
        public void Apply(bool mipmaps, bool unreadable) { }
    }
    sealed class Material : Object
    {
        public Texture mainTexture;
        public Color color;
        public Material() { }
        public Material(Material source) { mainTexture = source.mainTexture; }
    }
    sealed class RenderTexture
    {
        public static RenderTexture active;
        public static RenderTexture GetTemporary(int width, int height, int depth) => new();
        public static void ReleaseTemporary(RenderTexture value) { }
    }
    readonly struct Rect(float x, float y, float width, float height) { }
    static class Graphics { public static void Blit(Texture source, RenderTexture target) { } }
    static class Time { public static int frameCount; }
}

namespace RimWorld.Planet
{
    class WorldObject { public RimWorld.Faction Faction; }
    sealed class Settlement : WorldObject { }
}

namespace Verse
{
    class Thing { public RimWorld.Faction Faction; public IntVec3 Position; }
    sealed class Pawn : Thing { }
    class Gizmo { }
    class Designator
    {
        public void CanDesignateThing() { }
        public void DesignateThing() { }
    }
    readonly struct AcceptanceReport
    {
        public static implicit operator AcceptanceReport(bool value) => new();
    }
    sealed class Selector { public List<object> SelectedObjects { get; } = []; }
    readonly struct IntVec3(int x)
    {
        public readonly int x = x;
        public static implicit operator IntVec3(int x) => new(x);
        public bool Fogged(Map map) => map.Fogged.Contains(x);
    }
    sealed class Map
    {
        public int uniqueID;
        public RimWorld.Planet.WorldObject Parent;
        public RimWorld.Faction ParentFaction => Parent?.Faction;
        public MapPawns mapPawns = new();
        public ListerThings listerThings = new();
        public Multiplayer.Client.Factions.MapComponent component = new();
        public HashSet<int> Fogged = [];
    }
    sealed class MapPawns
    {
        public List<Pawn> spawned = [];
        public IReadOnlyList<Pawn> AllPawnsSpawned => spawned;
    }
    sealed class ListerThings
    {
        public List<Thing> fires = [];
        public List<Thing> ThingsOfDef(ThingDef def) => fires;
    }
    sealed class World
    {
        public WorldRenderer renderer = new();
        public Multiplayer.Client.Factions.SharedMapFactionStarts starts = new();
        public T GetComponent<T>() where T : class => starts as T;
    }
    sealed class WorldRenderer
    {
        public int Changes;
        public void Notify_StaticWorldObjectPosChanged() => Changes++;
    }
    static class Find
    {
        public static World World = new();
        public static List<Map> Maps = [];
        public static RimWorld.FactionManager FactionManager = new();
    }
    enum ProgramState { Playing }
    static class Current { public static ProgramState ProgramState = ProgramState.Playing; }
    static class UnityData { public static bool IsInMainThread = true; }
    static class Log { public static void WarningOnce(string text, int key) { } }
    readonly struct TaggedString(string value)
    {
        public readonly string value = value;
        public static implicit operator TaggedString(string value) => new(value);
    }
    static class TextExtensions
    {
        public static string Translate(this string value) => value;
        public static string GetLabelCap(this string value) => value;
        public static string ToStringWithSign(this int value) => value.ToString("+0;-0;0");
        public static bool NullOrEmpty(this string value) => string.IsNullOrEmpty(value);
        public static bool NullOrEmpty(this TaggedString value) => string.IsNullOrEmpty(value.value);
    }
    sealed class ThingDef { }
    sealed class LookTargets(List<Map> targets)
    {
        public List<Map> targets = targets;
        public TargetInfo PrimaryTarget => new() { Map = targets.FirstOrDefault() };
    }
    sealed class TargetInfo { public Map Map; }
}

namespace RimWorld
{
    using Verse;
    sealed class Faction
    {
        public static Faction OfPlayer;
        public string PlayerRelationKind = "Neutral";
        public int PlayerGoodwill;
        public bool Hidden;
        public int loadID;
        public bool defeated;
        public bool IsPlayer = true;
        public string Name;
        public UnityEngine.Color Color = UnityEngine.Color.white;
    }
    sealed class FactionManager
    {
        public List<Faction> AllFactionsListForReading = [];
        public IEnumerable<Faction> AllFactions => AllFactionsListForReading;
    }
    class Frame : Building { }
    class Building : Thing { }
    sealed class MinifiedThing : Thing { }
    class Blueprint : Thing { public virtual IEnumerable<Gizmo> GetGizmos() => []; }
    sealed class Blueprint_Build : Blueprint { public void ChangeStyleOfAllSelected() { } }
    sealed class Designator_Cancel : Designator { }
    sealed class Designator_Claim : Designator { }
    sealed class Designator_Forbid : Designator { }
    sealed class Designator_Unforbid : Designator { }
    sealed class Designator_Install : Designator
    {
        public Thing MiniToInstallOrBuildingToReinstall;
        public void CanDesignateCell() { }
        public void ProcessInput() { }
        public void DesignateSingleCell() { }
    }
    static class InstallBlueprintUtility { public static Thing ExistingBlueprintFor(Thing source) => source; }
    static class StorageGroupUtility { public static void StorageGroupMemberGizmos() { } }
    sealed class CompForbiddable
    {
        public bool forbiddenInt;
        public Thing parent;
        public void UpdateOverlayHandle() { }
    }
    sealed class Fire : Thing { }
    static class ThingDefOf { public static readonly ThingDef Fire = new(); }
    sealed class Alert_FireInHomeArea { public Fire FireInHomeArea => null; }
    sealed class Quest { }
    sealed class LetterDef { }
    class Letter { public int ID; public bool CanShowInLetterStack = true; }
    class ChoiceLetter : Letter
    {
        public Quest quest;
        public bool TimeoutActive;
        public TaggedString Label, Text;
        public string title;
        public bool radioMode;
        public LetterDef def;
        public LookTargets lookTargets;
        public Faction relatedFaction;
        public List<ThingDef> hyperlinkThingDefs;
        public List<object> hyperlinkHediffDefs;
    }
    sealed class StandardLetter : ChoiceLetter { }
    static class LetterMaker
    {
        public static ChoiceLetter MakeLetter(TaggedString label, TaggedString text, LetterDef def, LookTargets targets,
            Faction faction, List<ThingDef> hyperlinkThingDefs) => new();
    }
    sealed class LetterStack
    {
        public void ReceiveLetter(Letter letter, string debugInfo, int delayTicks = 0, bool playSound = true) { }
        public void ReceiveLetter(TaggedString label, TaggedString text, LetterDef def, LookTargets targets, Faction faction,
            Quest quest, List<ThingDef> hyperlinkThingDefs, string debugInfo, int delayTicks, bool playSound) { }
    }
    sealed class IncidentDef { public string defName; public Type workerClass; }
    sealed class IncidentParms
    {
        public Quest quest;
        public string questTag;
        public TaggedString customLetterLabel, customLetterText;
        public LetterDef customLetterDef;
        public object target;
    }
    class IncidentWorker
    {
        public IncidentDef def;
        public void SendIncidentLetter() { }
    }
    class IncidentWorker_Raid : IncidentWorker { public void TryExecuteWorker() { } }
    sealed class IncidentWorker_RaidEnemy : IncidentWorker_Raid { }
    sealed class IncidentWorker_AggressiveAnimals : IncidentWorker { }
    sealed class IncidentWorker_AnimalInsanitySingle : IncidentWorker { }
    sealed class IncidentWorker_AnimalInsanityMass : IncidentWorker { }
    sealed class IncidentWorker_Infestation : IncidentWorker { }
    sealed class IncidentWorker_DeepDrillInfestation : IncidentWorker { }
    sealed class IncidentWorker_CrashedShipPart : IncidentWorker { }
    sealed class IncidentWorker_MechCluster : IncidentWorker { }
    sealed class IncidentWorker_Flashstorm : IncidentWorker { }
    sealed class IncidentWorker_WastepackInfestation : IncidentWorker { }
    sealed class IncidentWorker_ChimeraAssault : IncidentWorker { }
    sealed class IncidentWorker_OrbitalDebris : IncidentWorker { }
    sealed class IncidentWorker_HeatWave : IncidentWorker { }
    sealed class IncidentWorker_ColdSnap : IncidentWorker { }
    sealed class IncidentWorker_MakeGameCondition : IncidentWorker { }
    sealed class IncidentWorker_CropBlight : IncidentWorker { }
    sealed class IncidentWorker_PsychicDrone : IncidentWorker { }
    static class PawnRelationUtility { public static void Notify_PawnsSeenByPlayer_Letter() { } }
    static class ShortCircuitUtility
    {
        public static void DoShortCircuit() { }
        public static void TryShortCircuitInRain() { }
    }
}

namespace Multiplayer.Client
{
    static class Multiplayer
    {
        public static object Client = new();
        public static MultiplayerGame game = new();
        public static GameComp GameComp => game.gameComp;
        public static WorldComp WorldComp => game.worldComp;
        public static RimWorld.Faction RealPlayerFaction;
        public static bool InInterface = true;
        public static bool Ticking, ExecutingCmds;
    }
    sealed class MultiplayerGame { public GameComp gameComp = new(); public WorldComp worldComp = new(); }
    sealed class GameComp { public bool multifaction = true; }
    sealed class WorldComp
    {
        public RimWorld.Faction spectatorFaction;
        public Dictionary<int, object> factionData = [];
    }
    static class OnMainThread { public static void Enqueue(Action action) => action(); }
    static class MpPriority { public const int MpFirst = 1000; }
    static class FactionExtensions
    {
        public static void PushFaction(Verse.Map map, RimWorld.Faction faction, bool force) { }
        public static void PopFaction() { }
    }
}

namespace Multiplayer.Client.Util
{
    static class TypeCache { public static IEnumerable<Type> AllSubtypesAndSelf(this Type type) => [type]; }
}

namespace Multiplayer.Client.Factions
{
    static class ItemOwnership { public static RimWorld.Faction Get(Verse.Thing item) => item.Faction; }
    static class AlliedJobs { public static bool CanInstall(RimWorld.Faction actor, RimWorld.Faction owner) => owner == null || actor == owner; }
    static class BuildingAccess { public static bool Shared(Verse.Thing thing, RimWorld.Faction faction) => false; }
    static class ColonyProperty { public static bool BuildingProtected(Verse.Thing thing, RimWorld.Faction faction) => false; }
    static class ColonyGravEngine { public static bool Foreign(Verse.Thing source) => false; }

    // Membership fixture. Production's native map/pawn adapter is covered by a
    // local-reference build, not this executable's managed presentation checks.
    static class SharedMapFactionArrival
    {
        public static int MembershipChecks;
        public static bool IsFactionMap(RimWorld.Faction faction, Verse.Map map)
        {
            MembershipChecks++;
            if (map.ParentFaction == faction) return true;
            foreach (var start in Verse.Find.World.starts.starts)
                if (start.factionId == faction.loadID && start.mapId == map.uniqueID) return true;
            var pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
                if (pawns[i].Faction == faction) return true;
            return false;
        }
    }
    sealed class SharedMapFactionStarts { public List<SharedMapFactionStart> starts = []; }
    sealed class SharedMapFactionStart { public int factionId, mapId; }
    sealed class MapComponent { public Dictionary<int, MapFactionData> factionData = []; }
    sealed class MapFactionData { public AreaManager areaManager = new(); }
    sealed class AreaManager { public HomeArea Home = new(); }
    sealed class HomeArea
    {
        public HashSet<int> cells = [];
        public bool this[Verse.IntVec3 position] => cells.Contains(position.x);
    }
    static class MapExtensions { public static MapComponent MpComp(this Verse.Map map) => map.component; }
}
