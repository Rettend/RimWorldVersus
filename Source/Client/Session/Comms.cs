using System;
using System.Linq;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Util;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Sound;

namespace Multiplayer.Client;

public static class Comms
{
    private static bool Connected => Multiplayer.Client?.State == ConnectionStateEnum.ClientPlaying &&
        !Multiplayer.arbiterInstance && !Multiplayer.IsReplay;

    internal static bool Live => Connected && !Multiplayer.session.desynced &&
        Current.ProgramState == ProgramState.Playing && Multiplayer.game?.gameComp != null &&
        !LongEventHandler.ShouldWaitForEvent && !TickPatch.Simulating && Find.World != null;

    public static long LatestSequence => Multiplayer.session?.feed.Latest ?? 0;
    public static CommsEntry[] ReadAfter(long sequence) => Multiplayer.session?.feed.After(sequence) ?? [];

    private static int[] Allies()
    {
        if (!Live) return [];
        var session = Multiplayer.session;
        var me = Find.FactionManager.GetById(session.myFactionId);
        if (!PlayerRelations.Player(me)) return [];
        return session.players.Where(p => !p.IsArbiter && p.id != session.playerId)
            .Select(p => p.factionId).Distinct().Where(id => id == me.loadID ||
                Find.FactionManager.GetById(id) is { } other && PlayerRelations.Pair(me, other) &&
                me.RelationWith(other, true)?.kind == FactionRelationKind.Ally).ToArray();
    }

    public static bool HasAllies => Allies().Length != 0;

    public static string SendChat(string text, bool allies = false)
    {
        if (!Connected) return "Not connected.";
        if (!CommsPolicy.ValidText(text)) return "Use 1 to 128 characters on one line.";
        var packet = ClientChatPacket.Create(text, Multiplayer.settings.helpOnlyUsableCommands);
        if (!packet.msg.StartsWith("/", StringComparison.Ordinal))
        {
            if (allies && (packet.factions = Allies()).Length == 0) return "No allies.";
            if (!Multiplayer.session.chatLimit.Admit(Environment.TickCount64)) return "Chat rate limit reached.";
        }
        Multiplayer.Client.Send(packet);
        return null;
    }

    public static string SendPing(string type, bool allies, int mapId = -1, int x = -1, int z = -1,
        string thingId = null, int tileId = -1, int layerId = 0)
    {
        if (!Live || !Multiplayer.settings.enablePings) return "Pings unavailable.";
        if (!Enum.TryParse<PingType>(type, true, out var kind) ||
            !Enum.IsDefined(kind) || !kind.ToString().Equals(type, StringComparison.OrdinalIgnoreCase))
            return "Unknown ping type.";

        ClientPingLocPacket packet;
        if (tileId >= 0)
        {
            if (thingId != null || mapId != -1 || x != -1 || z != -1 || !ValidTile(tileId, layerId))
                return "Invalid world target.";
            packet = new(-1, tileId, layerId, 0, 0);
        }
        else
        {
            if (tileId != -1 || layerId != 0 || mapId < -1) return "Invalid map target.";
            Thing thing = null;
            if (thingId != null)
            {
                if (x != -1 || z != -1 || thingId.Length > 256) return "Invalid thing target.";
                thing = Find.Maps.Where(m => mapId == -1 || m.uniqueID == mapId)
                    .SelectMany(m => m.listerThings.AllThings)
                    .FirstOrDefault(t => t.GetUniqueLoadID() == thingId);
                if (!Visible(thing) || Rank(thing) == 0) return "Thing unavailable.";
                mapId = thing.Map.uniqueID;
                x = thing.Position.x;
                z = thing.Position.z;
            }

            var map = mapId == -1 ? Find.CurrentMap : Find.Maps.GetById(mapId);
            var cell = new IntVec3(x, 0, z);
            if (map == null || !cell.InBounds(map)) return "Invalid map cell.";
            if (thing == null && !cell.Fogged(map))
                thing = cell.GetThingList(map).Where(t => Rank(t) > 0 && Visible(t))
                    .OrderByDescending(Rank).ThenByDescending(t => t.def.altitudeLayer).FirstOrDefault();
            packet = new(map.uniqueID, -1, -1, x, z) { thingId = thing?.thingIDNumber ?? -1 };
        }

        packet.type = kind;
        if (allies && (packet.factions = Allies()).Length == 0) return "No allies.";
        if (!packet.Valid) return "Invalid ping.";
        if (!Multiplayer.session.pingLimit.Admit(Environment.TickCount64)) return "Ping rate limit reached.";
        Multiplayer.Client.Send(packet);
        return null;
    }

    internal static bool Visible(Thing thing) => thing is { Spawned: true } && !thing.Fogged() &&
        (thing is not Pawn pawn || !pawn.IsHiddenFromPlayer());

    private static int Rank(Thing thing) => thing switch
    {
        Pawn => 4, Building => 3, Plant => 1, _ => thing.def.category == ThingCategory.Item ? 2 : 0
    };

    internal static bool ValidTile(int tile, int layer) => tile >= 0 && layer >= 0 &&
        Find.WorldGrid.PlanetLayers.TryGetValue(layer, out var planet) && planet.InBounds(tile);

    internal static void Receive(ServerChatPacket packet)
    {
        if (Multiplayer.arbiterInstance || Multiplayer.IsReplay) return;
        if (packet.playerId == -1 && !packet.allies && packet.msg != null)
        {
            Multiplayer.session.AddMsg(packet.msg, rawMessage: packet.rawMessage);
            return;
        }
        if (packet.playerId < 0 || packet.rawMessage || !CommsPolicy.ValidText(packet.msg)) return;
        if (Multiplayer.session.GetPlayerInfo(packet.playerId) is { IsArbiter: false } sender)
            Record(sender, packet.allies, packet.msg);
    }

    internal static void Receive(ServerPingLocPacket packet)
    {
        var data = packet.data;
        if (!Live || !Multiplayer.settings.enablePings || packet.playerId < 0 || !data.Valid ||
            Multiplayer.session.GetPlayerInfo(packet.playerId) is not { IsArbiter: false } sender) return;
        var ping = new PingInfo { player = sender.id, mapId = data.mapId, type = data.type };
        Thing thing = null;
        if (data.mapId == -1)
        {
            if (!ValidTile(data.planetTileId, data.planetTileLayer)) return;
            ping.planetTile = new PlanetTile(data.planetTileId, data.planetTileLayer);
            ping.label = "MpPingTile".Translate(data.planetTileId);
        }
        else
        {
            var map = Find.Maps.GetById(data.mapId);
            var cell = new IntVec3(data.x, 0, data.z);
            if (map == null || !cell.InBounds(map)) return;
            ping.mapLoc = cell.ToVector3Shifted();
            if (data.thingId >= 0 && !cell.Fogged(map) &&
                Multiplayer.ThingsById.TryGetValue(data.thingId, out var t) && t.Map == map &&
                Rank(t) > 0 && Visible(t) && (t is Pawn || t.OccupiedRect().Contains(cell)))
            {
                thing = t;
                if (t is Pawn) ping.pawnId = t.thingIDNumber;
            }
            var label = thing switch
            {
                Pawn => thing.LabelShort,
                Genepack => thing.def.label,
                _ => thing?.Label
            };
            ping.label = CommsFeed.TargetLabel(label, cell.x, cell.z);
        }

        var locations = Multiplayer.session.locationPings;
        locations.pings.RemoveAll(p => p.player == sender.id);
        locations.pings.Add(ping);
        locations.alertHidden = false;
        Record(sender, data.factions.Length != 0, null, ping, thing);
        var sound = data.type switch
        {
            PingType.Danger => "Message_ThreatSmall",
            PingType.Help => "Message_NegativeEvent",
            PingType.OnMyWay => "ColonistSelected",
            PingType.Attack => "Designate_Hunt",
            PingType.Trade => "ExecuteTrade",
            _ => "TinyBell"
        };
        DefDatabase<SoundDef>.GetNamedSilentFail(sound)?.PlayOneShotOnCamera();
    }

    private static void Record(PlayerInfo sender, bool allies, string text, PingInfo ping = null, Thing thing = null)
    {
        var session = Multiplayer.session;
        var own = session.playerId == sender.id;
        var cell = ping?.mapId >= 0;
        var world = ping?.mapId == -1;
        session.feed.Add(new(0, DateTime.UtcNow, sender.id, sender.username, sender.factionId, own,
            allies ? "allies" : "everyone", text, ping?.type.ToString(), cell ? ping.mapId : null,
            cell ? (int)ping.mapLoc.x : null, cell ? (int)ping.mapLoc.z : null,
            world ? ping.planetTile.tileId : null, world ? ping.planetTile.layerId : null,
            thing?.GetUniqueLoadID(), ping?.label));
        var prefix = allies ? $"[{"MpCommsAllies".Translate()}] " : "";
        var line = prefix + sender.username + ": " + (text ?? $"{ping.TypeLabel}, {ping.label}");
        var message = new CommsMessage(line, ping, !own && ChatWindow.Opened == null);
        session.AddMsg(message, !own && ping == null);
        if (message.show && ping != null) session.hasUnread = true;
    }
}
