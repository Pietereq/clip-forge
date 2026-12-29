using System.Buffers;
using System.IO;

namespace ClipForge.Core;

/// <summary>
/// The last N seconds of a live Matroska stream, kept in memory as whole clusters.
/// Data sits in pooled 64 KB blocks, so long sessions do not fragment the heap.
/// </summary>
public sealed class ReplayRing : IDisposable
{
    private const int SlabSize = 65536;
    private const long MaxBytes = 1_600_000_000L;
    // Matroska Cluster element
    private static readonly byte[] ClusterId = { 0x1F, 0x43, 0xB6, 0x75 };
    private const byte TimecodeId = 0xE7;
    private const byte Crc32Id = 0xBF;
    private const int Crc32Length = 6; // id, size and four bytes of the checksum

    private readonly object _lock = new();
    private readonly List<Cluster> _clusters = new();
    private byte[]? _header;
    private byte[] _pending = new byte[256 * 1024];
    private int _pendingLen;
    private int _scanFrom;
    private long _totalBytes;
    private bool _disposed;

    public int KeepSeconds { get; }

    public ReplayRing(int keepSeconds) => KeepSeconds = keepSeconds;

    /// <summary>Counted reference: a clip being saved keeps its clusters alive while the ring moves on.</summary>
    internal sealed class Cluster
    {
        public DateTimeOffset Ts;
        public int Length;
        private readonly List<(byte[] Buf, int Len)> _slabs = new();
        private int _refs = 1;

        public Cluster(ReadOnlySpan<byte> src, DateTimeOffset ts)
        {
            Ts = ts;
            Length = src.Length;
            while (src.Length > 0)
            {
                int take = Math.Min(src.Length, SlabSize);
                byte[] slab = ArrayPool<byte>.Shared.Rent(SlabSize);
                src[..take].CopyTo(slab);
                _slabs.Add((slab, take));
                src = src[take..];
            }
        }

        public void AddRef() => Interlocked.Increment(ref _refs);

        public void Release()
        {
            if (Interlocked.Decrement(ref _refs) != 0) return;
            foreach (var (buf, _) in _slabs) ArrayPool<byte>.Shared.Return(buf);
            _slabs.Clear();
        }

        public void WriteTo(Stream s)
        {
            foreach (var (buf, len) in _slabs) s.Write(buf, 0, len);
        }
    }

    public sealed class Snapshot : IDisposable
    {
        private readonly byte[] _header;
        private readonly byte[] _tail;
        private List<Cluster>? _clusters;

        public DateTimeOffset Origin { get; }

        internal Snapshot(byte[] header, List<Cluster> clusters, byte[] tail, DateTimeOffset origin)
        {
            _header = header;
            _clusters = clusters;
            _tail = tail;
            Origin = origin;
        }

        public void WriteTo(Stream s)
        {
            s.Write(_header);
            foreach (var c in _clusters!) c.WriteTo(s);
            s.Write(_tail);
        }

        public void Dispose()
        {
            if (_clusters == null) return;
            foreach (var c in _clusters) c.Release();
            _clusters = null;
        }
    }

    public (long Bytes, DateTimeOffset? OldestTs) Usage()
    {
        lock (_lock) return (_totalBytes + _pendingLen, _clusters.Count > 0 ? _clusters[0].Ts : null);
    }

    public void Feed(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_disposed) return;
            if (_pendingLen + data.Length > _pending.Length)
                Array.Resize(ref _pending, Math.Max(_pending.Length * 2, _pendingLen + data.Length));
            data.CopyTo(_pending.AsSpan(_pendingLen));
            _pendingLen += data.Length;

            while (true)
            {
                int idx = FindCluster(_scanFrom);
                if (idx < 0) break;
                var part = _pending.AsSpan(0, idx);
                if (_header == null) _header = part.ToArray();
                else
                {
                    _clusters.Add(new Cluster(part, now));
                    _totalBytes += idx;
                    Trim(now);
                }
                int rem = _pendingLen - idx;
                Buffer.BlockCopy(_pending, idx, _pending, 0, rem);
                _pendingLen = rem;
                _scanFrom = ClusterId.Length; // skip the start marker of the cluster now being collected
            }
        }
    }

    private void Trim(DateTimeOffset now)
    {
        var cutoff = now.AddSeconds(-KeepSeconds);
        int drop = 0;
        while (_clusters.Count - drop > 2 && (_clusters[drop].Ts < cutoff || _totalBytes > MaxBytes))
        {
            _totalBytes -= _clusters[drop].Length;
            _clusters[drop].Release();
            drop++;
        }
        if (drop > 0) _clusters.RemoveRange(0, drop);
    }

    /// <summary>
    /// Finds the next cluster start. The four marker bytes can also occur inside video data by chance,
    /// so the size field and the elements behind them are checked too.
    /// </summary>
    private int FindCluster(int from)
    {
        while (true)
        {
            int rel = _pending.AsSpan(from, _pendingLen - from).IndexOf(ClusterId);
            if (rel < 0)
            {
                _scanFrom = Math.Max(from, _pendingLen - (ClusterId.Length - 1));
                return -1;
            }
            int idx = from + rel;
            int sizeAt = idx + ClusterId.Length;
            if (sizeAt >= _pendingLen) { _scanFrom = idx; return -1; }
            int sizeLen = System.Numerics.BitOperations.LeadingZeroCount((uint)_pending[sizeAt] << 24) + 1;
            if (sizeLen <= 8)
            {
                int tcAt = sizeAt + sizeLen;
                if (tcAt >= _pendingLen) { _scanFrom = idx; return -1; }
                if (_pending[tcAt] == Crc32Id)
                {
                    tcAt += Crc32Length; // ffmpeg puts a checksum in front of the timecode
                    if (tcAt >= _pendingLen) { _scanFrom = idx; return -1; }
                }
                if (_pending[tcAt] == TimecodeId) return idx;
            }
            from = idx + 1;
        }
    }

    /// <summary>The newest seconds, ready to be written to a file. Null while nothing has been collected yet.</summary>
    public Snapshot? TakeLast(double seconds, DateTimeOffset now, DateTimeOffset fallbackOrigin)
    {
        lock (_lock)
        {
            if (_disposed || _header == null) return null;
            var from = now.AddSeconds(-(seconds + 1.5));
            var chosen = _clusters.Where(c => c.Ts >= from).ToList();
            if (chosen.Count == 0 && _clusters.Count > 0) chosen.Add(_clusters[^1]);
            byte[] tail = _pendingLen > 16 ? _pending[.._pendingLen] : Array.Empty<byte>();
            if (chosen.Count == 0 && tail.Length == 0) return null;
            foreach (var c in chosen) c.AddRef();
            return new Snapshot(_header, chosen, tail, chosen.Count > 0 ? chosen[0].Ts : fallbackOrigin);
        }
    }

    public void ReadFrom(Stream source, CancellationToken token)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(SlabSize);
        try
        {
            while (!token.IsCancellationRequested)
            {
                int n = source.Read(chunk, 0, SlabSize);
                if (n <= 0) break;
                Feed(chunk.AsSpan(0, n), DateTimeOffset.UtcNow);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(chunk); }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var c in _clusters) c.Release();
            _clusters.Clear();
            _pendingLen = 0;
            _totalBytes = 0;
        }
    }
}
