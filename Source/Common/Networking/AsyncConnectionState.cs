using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Multiplayer.Common.Networking.Packet;

namespace Multiplayer.Common;

public abstract class AsyncConnectionState(ConnectionBase connection) : MpConnectionState(connection)
{
    private PendingPacket? pending;

    public Task? CurrentTask { get; private set; }

    public override void StartState()
    {
        async Task RunStateCatch()
        {
            try
            {
                await RunState();
            }
            catch (OperationCanceledException) when (!alive) { }
            catch (Exception e)
            {
                ServerLog.Error($"Exception in state {GetType().Name}: {e}");
                Player.Disconnect(MpDisconnectReason.StateException);
            }
        }

        CurrentTask = RunStateCatch();
    }

    protected abstract Task RunState();

    public override void OnDisconnect()
    {
        alive = false;
        var source = pending;
        pending = null;
        source?.SetResult(null);
    }

    private PacketAwaitable<T> Wait<T>(Packets packet, Func<ByteReader?, T> read, bool fragmented = false)
    {
        if (!alive) throw new OperationCanceledException();
        if (pending != null) throw new InvalidOperationException($"Already waiting for another packet: {pending.Type}");
        ServerLog.Verbose($"{connection} waiting for {packet}");
        pending = new PendingPacket(packet) { Fragment = fragmented };
        return new PacketAwaitable<T>(pending, read);
    }

    protected PacketAwaitable<ByteReader> Packet(Packets packet) =>
        Wait(packet, reader => reader ?? throw new OperationCanceledException());

    protected PacketAwaitable<ByteReader?> PacketOrNull(Packets packet) => Wait(packet, reader => reader);

    protected PacketAwaitable<T> TypedPacket<T>() where T : struct, IPacket =>
        Wait(PacketTypeInfo<T>.Id, reader => Bind<T>(reader ?? throw new OperationCanceledException()),
            PacketTypeInfo<T>.AllowFragmented);

    protected PacketAwaitable<T?> TypedPacketOrNull<T>() where T : struct, IPacket =>
        Wait<T?>(PacketTypeInfo<T>.Id, reader => reader == null ? null : Bind<T>(reader),
            PacketTypeInfo<T>.AllowFragmented);

    private static T Bind<T>(ByteReader reader) where T : struct, IPacket
    {
        var packet = default(T);
        try
        {
            packet.Bind(new PacketReader(reader));
            return packet;
        }
        catch (Exception e)
        {
            ServerLog.Error($"Failed to bind packet {PacketTypeInfo<T>.Id}: {e}");
            throw;
        }
    }

    public override PacketHandlerInfo? GetPacketHandler(Packets packet)
    {
        if (pending is not { } source || source.Type != packet) return base.GetPacketHandler(packet);
        return new PacketHandlerInfo((_, data) =>
        {
            // The continuation can register the next packet or replace this state immediately.
            pending = null;
            source.SetResult(data);
        }, source.Fragment);
    }
}

internal sealed class PendingPacket(Packets type) : InlineCompletion<ByteReader?>
{
    public Packets Type { get; } = type;
    public bool Fragment { get; set; }
}

public readonly struct PacketAwaitable<T> : INotifyCompletion
{
    private readonly PendingPacket source;
    private readonly Func<ByteReader?, T> read;

    internal PacketAwaitable(PendingPacket source, Func<ByteReader?, T> read) =>
        (this.source, this.read) = (source, read);

    public void OnCompleted(Action continuation) => source.OnCompleted(continuation);
    public bool IsCompleted => source.IsCompleted;
    public T GetResult() => read(source.GetResult());
    public PacketAwaitable<T> GetAwaiter() => this;

    public PacketAwaitable<T> Fragmented()
    {
        source.Fragment = true;
        return this;
    }
}
