global using IPC.Plc.Framework.Compatibility;
global using System.Net.Http;
using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;

namespace IPC.Plc.Framework.Compatibility;

/// <summary>为通信层补充 CLR 4 上的基础库兼容实现。 Small CLR 4 equivalents of the BCL operations used by the communication code.</summary>
internal static partial class Compat
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static int _seed = Environment.TickCount;
    [ThreadStatic] private static Random? _random;
    internal static Random Random => _random ??= new Random(Interlocked.Increment(ref _seed));
    internal static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;
    internal static long TickCount64 => Clock.ElapsedMilliseconds;
    internal static TimeSpan GetElapsedTime(long start) =>
        TimeSpan.FromTicks((long)((Stopwatch.GetTimestamp() - start) * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
    internal static int Clamp(int value, int min, int max) =>
        min > max ? throw new ArgumentException("Invalid interval.") : Math.Max(min, Math.Min(value, max));
    internal static long Clamp(long value, long min, long max) =>
        min > max ? throw new ArgumentException("Invalid interval.") : Math.Max(min, Math.Min(value, max));
    internal static bool IsFinite(double value) => !double.IsInfinity(value) && !double.IsNaN(value);
    internal static bool IsAsciiLetterUpper(char c) => c is >= 'A' and <= 'Z';
    internal static bool IsAsciiLetter(char c) => IsAsciiLetterUpper(c) || c is >= 'a' and <= 'z';
    internal static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
    internal static bool IsAsciiLetterOrDigit(char c) => IsAsciiLetter(c) || IsAsciiDigit(c);
    internal static bool IsAsciiHexDigit(char c) => HexValue(c) >= 0;

    internal static void ThrowIfDisposed(bool disposed, object instance)
    {
        if (disposed) throw new ObjectDisposedException(instance.GetType().FullName);
    }
    internal static ValueTask<T> FromResult<T>(T value) => new(value);
    internal static ValueTask FromException(Exception error) => new(Task.FromException(error));
    internal static ValueTask<T> FromException<T>(Exception error) => new(Task.FromException<T>(error));

    internal static void Deconstruct<K,V>(this KeyValuePair<K,V> entry, out K key, out V value)
    {
        key = entry.Key;
        value = entry.Value;
    }

    internal static IEnumerable<T[]> Chunk<T>(this IEnumerable<T> source, int size)
    {
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        using var it = source.GetEnumerator();
        while (it.MoveNext())
        {
            var chunk = new T[size];
            int n = 0;
            do { chunk[n++] = it.Current; } while (n < size && it.MoveNext());
            if (n != size) Array.Resize(ref chunk, n);
            yield return chunk;
        }
    }
    internal static bool TryDequeue<T>(this Queue<T> queue, out T item)
    {
        if (queue.Count == 0) { item = default!; return false; }
        item = queue.Dequeue();
        return true;
    }
    internal static bool TryPeek<T>(this Queue<T> queue, out T item)
    {
        if (queue.Count == 0) { item = default!; return false; }
        item = queue.Peek();
        return true;
    }
    internal static bool Remove<K,V>(this Dictionary<K,V> dict, K key, out V value) =>
        dict.TryGetValue(key, out value) && dict.Remove(key);
    internal static V GetValueOrDefault<K,V>(this IReadOnlyDictionary<K,V> dict, K key, V fallback = default!) =>
        dict.TryGetValue(key, out V value) ? value : fallback;

    internal static byte[] Sha256(byte[] bytes)
    {
        using var hash = SHA256.Create();
        return hash.ComputeHash(bytes);
    }
    internal static byte[] Sha256(Stream stream)
    {
        using var hash = SHA256.Create();
        return hash.ComputeHash(stream);
    }
    internal static string ToHexString(byte[] data, int start, int count) => ToHexString(data.AsSpan(start, count));
    internal static string ToHexString(ReadOnlySpan<byte> data)
    {
        const string hex = "0123456789ABCDEF";
        var chars = new char[checked(data.Length * 2)];
        for (int i = 0; i < data.Length; i++)
        {
            chars[2 * i] = hex[data[i] >> 4];
            chars[2 * i + 1] = hex[data[i] & 15];
        }
        return new string(chars);
    }
    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1
    };
    internal static byte[] FromHexString(string data)
    {
        var bytes = new byte[data.Length / 2];
        if (FromHexString(data.AsSpan(), bytes, out _, out _) != OperationStatus.Done)
            throw new FormatException("Invalid hexadecimal string.");
        return bytes;
    }
    internal static OperationStatus FromHexString(ReadOnlySpan<char> data, Span<byte> bytes, out int consumed, out int written)
    {
        consumed = written = 0;
        while (consumed < data.Length)
        {
            if (data.Length - consumed < 2) return OperationStatus.NeedMoreData;
            if (written == bytes.Length) return OperationStatus.DestinationTooSmall;
            int high = HexValue(data[consumed]), low = HexValue(data[consumed + 1]);
            if ((high | low) < 0) return OperationStatus.InvalidData;
            bytes[written++] = (byte)((high << 4) | low);
            consumed += 2;
        }
        return OperationStatus.Done;
    }
}
