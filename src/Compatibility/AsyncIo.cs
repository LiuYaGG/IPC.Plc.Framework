using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace IPC.Plc.Framework.Compatibility;

internal static partial class Compat
{
    // CLR 4 cannot reliably interrupt a NetworkStream read just by passing a token.
    // Closing that connection retires its pending I/O before the device reconnects.
    private static CancellationTokenRegistration AbortOnCancel(IDisposable transport, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return token.Register(static obj =>
        {
            try { ((IDisposable)obj!).Dispose(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
        }, transport, useSynchronizationContext: false);
    }

    internal static async Task<IPAddress[]> GetHostAddressesAsync(string host, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IPAddress.TryParse(host, out var ip)) return new[] { ip };
        var task = Dns.GetHostAddressesAsync(host);
        await WaitForCompletion(task, Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
        return await task.ConfigureAwait(false);
    }

    internal static async Task ConnectAsync(this TcpClient client, string host, int port, CancellationToken token)
    {
        using var release = AbortOnCancel(client, token);
        try { await WaitForCompletion(client.ConnectAsync(host, port), Timeout.InfiniteTimeSpan, token).ConfigureAwait(false); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        token.ThrowIfCancellationRequested();
    }
    internal static async Task ConnectAsync(this TcpClient client, IPAddress address, int port, CancellationToken token)
    {
        using var release = AbortOnCancel(client, token);
        try { await client.ConnectAsync(address, port).ConfigureAwait(false); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        token.ThrowIfCancellationRequested();
    }
    internal static async Task ConnectAsync(this Socket socket, string host, int port, CancellationToken token)
    {
        using var release = AbortOnCancel(socket, token);
        try { await WaitForCompletion(socket.ConnectAsync(host, port), Timeout.InfiniteTimeSpan, token).ConfigureAwait(false); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
        token.ThrowIfCancellationRequested();
    }
    internal static async Task<UdpReceiveResult> ReceiveAsync(this UdpClient client, CancellationToken token)
    {
        using var release = AbortOnCancel(client, token);
        try { return await client.ReceiveAsync().ConfigureAwait(false); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }
    internal static async Task<int> SendAsync(this UdpClient client, byte[] payload, CancellationToken token)
    {
        using var release = AbortOnCancel(client, token);
        try { return await client.SendAsync(payload, payload.Length).ConfigureAwait(false); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }

    internal static async ValueTask WriteAsync(this Stream stream, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        if (bytes.IsEmpty) return;
        if (!MemoryMarshal.TryGetArray(bytes, out var segment))
            segment = new ArraySegment<byte>(bytes.ToArray());
        using var release = AbortOnCancel(stream, token);
        try { await stream.WriteAsync(segment.Array!, segment.Offset, segment.Count, token).ConfigureAwait(false); }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }

    internal static async ValueTask<int> ReadAsync(this Stream stream, Memory<byte> bytes, CancellationToken token)
    {
        if (bytes.IsEmpty) return 0;
        bool arrayBacked = MemoryMarshal.TryGetArray<byte>(bytes, out var segment);
        if (!arrayBacked) segment = new ArraySegment<byte>(new byte[bytes.Length]);
        using var release = AbortOnCancel(stream, token);
        try
        {
            int read = await stream.ReadAsync(segment.Array!, segment.Offset, segment.Count, token).ConfigureAwait(false);
            if (!arrayBacked) segment.Array!.AsMemory(0, read).CopyTo(bytes);
            return read;
        }
        catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }

    internal static async ValueTask ReadExactlyAsync(this Stream stream, Memory<byte> bytes, CancellationToken token = default)
    {
        while (!bytes.IsEmpty)
        {
            int count = await stream.ReadAsync(bytes, token).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException("Stream closed before the complete frame arrived.");
            bytes = bytes.Slice(count);
        }
    }
    internal static void ReadExactly(this Stream stream, byte[] bytes)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            int count = stream.Read(bytes, offset, bytes.Length - offset);
            if (count == 0) throw new EndOfStreamException();
            offset += count;
        }
    }

    // The operation may intentionally outlive this wait (e.g. a heartbeat while reading).
    // Observe a later fault without keeping a timer or a token registration after success.
    private static async Task WaitForCompletion(Task task, TimeSpan timeout, CancellationToken token)
    {
        if (!task.IsCompleted && (timeout != Timeout.InfiniteTimeSpan || token.CanBeCanceled))
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task delay = Task.Delay(timeout, deadline.Token);
            if (await Task.WhenAny(task, delay).ConfigureAwait(false) != task)
            {
                _ = task.ContinueWith(static t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("Operation timed out.");
            }
            deadline.Cancel();
        }
        await task.ConfigureAwait(false);
    }
    internal static Task WaitAsync(this Task task, TimeSpan timeout, CancellationToken token = default) =>
        WaitForCompletion(task, timeout, token);
    internal static async Task<T> WaitAsync<T>(this Task<T> task, TimeSpan timeout, CancellationToken token = default)
    {
        await WaitForCompletion(task, timeout, token).ConfigureAwait(false);
        return await task.ConfigureAwait(false);
    }
}

// A single-consumer, monotonic schedule. Skip expired ticks instead of accumulating callbacks.
internal sealed class PeriodicTimer : IDisposable
{
    private readonly long _period;
    private long _target;
    private volatile bool _disposed;
    public PeriodicTimer(TimeSpan period)
    {
        _period = (long)period.TotalMilliseconds;
        if (_period <= 0 || _period > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(period));
        _target = Compat.TickCount64 + _period;
    }
    public async ValueTask<bool> WaitForNextTickAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long delay = _target - Compat.TickCount64;
        if (delay > 0) await Task.Delay((int)delay, token).ConfigureAwait(false);
        long now = Compat.TickCount64;
        _target += (Math.Max(0L, now - _target) / _period + 1) * _period;
        return !_disposed;
    }
    public void Dispose() => _disposed = true;
}
