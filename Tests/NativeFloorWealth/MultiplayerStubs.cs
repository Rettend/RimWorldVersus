using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

// Only Multiplayer's outer managers are fixtures. TerrainGrid, WealthWatcher,
// their IL, cached values, fog bits, defs and Scribe are the real installed API.
namespace Multiplayer.Client
{
    internal static class TickPatch { internal static Faction currentExecutingCmdFaction; }

    internal sealed record CaravanFormingSession(Faction faction);
    internal static class SyncMethods { }
    internal static class SyncDelegates { }
    internal record TabStorageWrapper(object Storage);
    internal record PenAnimalsWrapper(object PenMarker);
    internal record PenAutocutWrapper(object PenMarker);
    internal record DefaultAutocutWrapper(object AutoCut);
    internal record BillConfigWrapper(Bill Bill);

    internal static class Multiplayer
    {
        internal static object Client = new();
        internal static GameState game = new();
        internal static bool ExecutingCmds = true;
        internal static bool InInterface;
        internal static Faction RealPlayerFaction => Faction.OfPlayer;
    }

    internal static class MpPriority { internal const int MpFirst = 800, MpLast = 0; }
    internal static class ThingContext { internal static Stack<(Thing, Map)> stack = new(); }

    internal sealed class GameState
    {
        internal GameComp gameComp = new();
        internal WorldComp worldComp = new();
        internal List<MultiplayerMapComp> mapComps = new();
        internal int terrainWriteIndex;
    }

    internal sealed class WorldComp { internal List<int> eliminatedOwners = new(); }
    internal static class DrawInspectPaneStringMarker { internal static ISelectable drawingFor => null; }

    internal sealed class GameComp { internal bool multifaction = true; }

    internal sealed class FactionMapData
    {
        internal int factionId;
        internal Faction colony;
        internal FactionMapData[] allies = [];
        internal AreaManager areaManager;
        internal ZoneManager zoneManager;
        internal HaulDestinationManager haulDestinationManager;
    }

    internal sealed class MultiplayerMapComp(Map map)
    {
        internal Map map = map;
        internal TerrainOwnership terrainOwnership;
        internal SortedDictionary<int, FactionMapData> factionData = new();
        internal FactionMapData[] Residents => factionData.Values.ToArray();
        internal Dictionary<int, MultiplayerMapComp> customFactionData = new();
        internal bool SetAllowed(Thing item, bool allowed) => allowed ? unforbidden.Add(item) : unforbidden.Remove(item);
        internal int selectedFaction;
        internal HashSet<Thing> unforbidden = new();
        internal IEnumerable<MultiplayerMapComp> Permissions => [this];
        internal MultiplayerMapComp GetCustomFactionData(Faction faction) => this;
        internal MultiplayerMapComp GetCurrentCustomFactionData() => this;
        internal void Notify_ThingDespawned(Thing thing) { }
        internal Dictionary<WealthWatcher, Faction> watchers = new();
    }

    internal static class Extensions
    {
        internal static MultiplayerMapComp MpComp(this Map map) => Multiplayer.game.mapComps.FirstOrDefault(c => c.map == map);
        internal static Faction GetById(this FactionManager manager, int id) => manager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == id);
    }
}

namespace Multiplayer.Client.ModCompat
{
    internal static class SensibleBeds
    {
        internal static void Forget(Pawn pawn, Building_Bed bed) { }
    }

    internal static class PersonalDoors
    {
        internal static bool IsDoorList(CompAssignableToPawn comp) => false;
    }
}

namespace Multiplayer.Client.Patches
{
    internal record struct StylingData(Pawn pawn, Building_StylingStation stylingStation = null,
        Dictionary<Apparel, UnityEngine.Color> apparelColors = null);
}

namespace Multiplayer.Client.Persistent
{
    internal sealed record RitualSession(Faction owner);
    internal sealed record PsychicRitualSession(Faction owner);
    internal sealed record TransporterLoading(Faction faction, List<CompTransporter> transporters);
    internal sealed record MpTradeSession(Faction NegotiatorFaction);
    internal sealed record MpTransferableReference(object session);
    internal static class RedirectRitualDialogCast { }
    internal static class CancelDialogSplitCaravanCtor { }
    internal static class DialogFormCaravanCtorPatch { }
    internal sealed record CaravanSplittingSession(RimWorld.Planet.Caravan Caravan);
    internal sealed record MapPortalSession(MapPortal portal, Faction owner);
    internal sealed record GrowthMomentSession(Faction Owner)
    {
        internal static Faction Recipient(ChoiceLetter_GrowthMoment letter) => letter.pawn.Faction;
    }
}

namespace Multiplayer.Client.Factions
{
    internal static class ColonyIdeology
    {
        internal static bool Allowed(Precept precept, Faction actor) => precept == null;
    }

    internal static class IdeoOwnership
    {
        internal static bool CanApply(Ideo live, Ideo draft, Faction actor) => false;
    }

    internal static partial class ColonyProperty
    {
        internal static bool Protected(Faction owner, Faction actor) => PlayerRelations.Pair(owner, actor);
    }

    internal static class Delivery
    {
        internal static Faction Recipient(Quest quest) => FactionExtensions.owners.GetValueOrDefault(quest);
    }

    internal static class PlayerRelations
    {
        internal static bool Active => Multiplayer.Client != null && Multiplayer.game.gameComp.multifaction;
        internal static bool Player(Faction faction) => faction?.IsPlayer == true;
        internal static bool Participating(Faction faction) => Player(faction) && !faction.defeated;
        internal static bool Allied(Faction a, Faction b) =>
            Pair(a, b) && a.RelationWith(b, allowNull: true)?.kind == FactionRelationKind.Ally;
        internal static bool Pair(Faction a, Faction b) => Active && a != b && Player(a) && Player(b);
    }

    internal static class AlliedJobs
    {
        internal static bool LivingAllies(Faction actor, Faction owner) => BuildingAccess.Allies(actor, owner);
    }

    internal static class AlliedItems
    {
        internal static bool Set(Map map, Thing thing, bool allowed)
        {
            var set = map.MpComp().unforbidden;
            return allowed ? set.Add(thing) : set.Remove(thing);
        }
    }

    internal static class AlliedStorage
    {
        internal static FactionMapData Current(Map map) =>
            map?.MpComp()?.Residents.FirstOrDefault(data => data.zoneManager == map.zoneManager);

        internal static Faction Owner(object target) => target switch
        {
            Thing thing => thing.Faction,
            ThingComp comp => comp.parent?.Faction,
            _ => throw new NotSupportedException()
        };
    }

    internal static class AlliedBills
    {
        internal static bool Accessible(ISlotGroup slot, Faction actor) => throw new NotSupportedException();
    }

    internal static class SharedMapIncidentContext
    {
        internal static bool IsSharedResident(Map map, Faction faction) => map.MpComp().factionData.Count > 1;
    }

    internal static class NativeMapIncidentState
    {
        internal static Faction WealthFaction(WealthWatcher watcher) => watcher.map.MpComp()?.watchers.GetValueOrDefault(watcher);

        internal static IDisposable EnterMapManagers(Map map, Faction faction)
        {
            if (map == null) return null;
            var comp = map.MpComp();
            int before = comp.selectedFaction;
            comp.selectedFaction = faction.loadID;
            return new Scope(() => comp.selectedFaction = before);
        }
    }

    internal static class FactionExtensions
    {
        internal static Dictionary<Quest, Faction> owners = new();
        internal static bool TryGetPlayerFaction(this Quest quest, out Faction faction) => owners.TryGetValue(quest, out faction);
        internal static Stack<Faction> stack = new();

        internal static void PushFaction(Map map, Faction faction, bool force)
        {
            stack.Push(Find.FactionManager.ofPlayer);
            Find.FactionManager.ofPlayer = faction;
        }

        internal static void PopFaction() => Find.FactionManager.ofPlayer = stack.Pop();
    }

    internal sealed class Scope(Action cleanup) : IDisposable
    {
        public void Dispose() => cleanup();
    }
}
