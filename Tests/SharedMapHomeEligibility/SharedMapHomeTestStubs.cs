// Minimal managed fixtures for the linked production eligibility/patch code.
// These do not run RimWorld, Harmony, storyteller ticks or incident execution.
namespace HarmonyLib
{
    enum MethodType { Getter }
    [System.AttributeUsage(System.AttributeTargets.Class)]
    sealed class HarmonyPatch : System.Attribute
    {
        public HarmonyPatch(System.Type type, string method) { }
        public HarmonyPatch(System.Type type, string method, MethodType methodType) { }
    }
}

namespace RimWorld
{
    sealed class Faction
    {
        public static Faction OfPlayer;
        public static Faction OfPlayerSilentFail => OfPlayer;
        public bool IsPlayer = true;
        public bool defeated;
        public int loadID;
    }

    sealed class IncidentTargetTagDef { }
    static class IncidentTargetTagDefOf
    {
        public static readonly IncidentTargetTagDef Map_PlayerHome = new();
        public static readonly IncidentTargetTagDef Map_Misc = new();
    }
}

namespace RimWorld.Planet
{
    class MapParent
    {
        public WorldObjectDef def = new();
        public RimWorld.Faction Faction;
    }
    sealed class WorldObjectDef { public bool canBePlayerHome = true; }
    sealed class Settlement : MapParent
    {
        public Verse.Map Map => Verse.Current.Game?.Maps.FirstOrDefault(map => map.info?.parent == this);
        public IEnumerable<RimWorld.IncidentTargetTagDef> IncidentTargetTags() => [];
    }
}

namespace Verse
{
    sealed class MapInfo { public RimWorld.Planet.MapParent parent; }
    sealed class Map
    {
        public MapInfo info = new();
        public bool Disposed;
        public bool IsPocketMap;
        public int uniqueID;
        public bool IsPlayerHome => false;
    }
    sealed class World
    {
        public Multiplayer.Client.Factions.SharedMapFactionStarts starts = new();
        public T GetComponent<T>() where T : class => starts as T;
    }
    sealed class Game { public List<Map> Maps = []; }
    static class Current { public static Game Game = new(); }
    static class Find
    {
        public static List<Map> Maps => Current.Game?.Maps;
        public static World World = new();
    }
}

namespace Multiplayer.Client
{
    static class Multiplayer
    {
        public static object Client = new();
        public static MultiplayerGame game = new();
        // Intentionally unrelated to OfPlayer: results must never use this.
        public static RimWorld.Faction RealPlayerFaction;
    }
    sealed class MultiplayerGame
    {
        public GameComp gameComp = new();
        public WorldComp worldComp = new();
    }
    sealed class GameComp { public bool multifaction = true; }
    sealed class WorldComp { public RimWorld.Faction spectatorFaction; }
}

namespace Multiplayer.Client.Factions
{
    sealed class SharedMapFactionStarts { public List<SharedMapFactionStart> starts = []; }
    sealed class SharedMapFactionStart
    {
        public int factionId;
        public int mapId;
    }
}
