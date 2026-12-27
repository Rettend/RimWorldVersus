using System.Collections.Generic;
using System.Linq;

namespace Multiplayer.Common
{
    public class ScheduledCommand(CommandType type, int ticks, int factionId, int mapId, int playerId, byte[] data, int sequence = 0)
    {
        public const int NoFaction = -1;
        public const int Global = -1;
        public const int NoPlayer = -1;

        public readonly CommandType type = type;
        public readonly int ticks = ticks;
        public readonly int factionId = factionId;
        public readonly int mapId = mapId;
        public readonly int playerId = playerId;
        public readonly byte[] data = data;
        public readonly int sequence = sequence;

        public static Queue<ScheduledCommand> Merge(Dictionary<int, List<ScheduledCommand>> streams) =>
            new(streams.OrderBy(pair => pair.Key).SelectMany(pair => pair.Value)
                .OrderBy(cmd => cmd.ticks).ThenBy(cmd => cmd.sequence));

        public override string ToString() =>
            $"Cmd: {type}, faction: {factionId}, map: {mapId}, ticks: {ticks}, player: {playerId}";

        public static byte[] Serialize(ScheduledCommand cmd)
        {
            ByteWriter writer = new ByteWriter();
            writer.WriteEnum(cmd.type);
            writer.WriteInt32(cmd.ticks);
            writer.WriteInt32(cmd.factionId);
            writer.WriteInt32(cmd.mapId);
            writer.WriteInt32(cmd.playerId);
            writer.WritePrefixedBytes(cmd.data);
            writer.WriteInt32(cmd.sequence);

            return writer.ToArray();
        }

        public static ScheduledCommand Deserialize(ByteReader data)
        {
            CommandType cmd = data.ReadEnum<CommandType>();
            int ticks = data.ReadInt32();
            int factionId = data.ReadInt32();
            int mapId = data.ReadInt32();
            int playerId = data.ReadInt32();
            byte[] extraBytes = data.ReadPrefixedBytes()!;

            return new ScheduledCommand(cmd, ticks, factionId, mapId, playerId, extraBytes, data.Left == 0 ? 0 : data.ReadInt32());
        }

        public static List<ScheduledCommand> DeserializeCmds(byte[] data)
        {
            var reader = new ByteReader(data);

            int count = reader.ReadInt32();
            var result = new List<ScheduledCommand>(count);
            for (int i = 0; i < count; i++)
                result.Add(Deserialize(new ByteReader(reader.ReadPrefixedBytes()!)));

            return result;
        }

        public static byte[] SerializeCmds(List<ScheduledCommand> cmds)
        {
            ByteWriter writer = new ByteWriter();

            writer.WriteInt32(cmds.Count);
            foreach (var cmd in cmds)
                writer.WritePrefixedBytes(Serialize(cmd));

            return writer.ToArray();
        }
    }
}
