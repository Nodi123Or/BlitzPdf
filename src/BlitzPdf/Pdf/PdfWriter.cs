using System.IO.Compression;
using System.Runtime.ExceptionServices;

namespace BlitzPdf.Pdf;

/// <summary>
/// Low level of the PDF file: header, indirect objects, streams (with Flate compression),
/// the classic xref table and the trailer. Objects are written in the order they arrive and go straight to the output
/// <see cref="Stream"/> (in blocks), so memory does not grow with the document size.
/// </summary>
internal sealed class PdfWriter : IDisposable
{
    private const int FlushThreshold = 128 * 1024;

    /// <summary>Streams of at least this size can be compressed on another thread (smaller ones immediately, since the work is tiny).</summary>
    internal const int ParallelCompressionThreshold = 8 * 1024;

    /// <summary>Maximum number of streams waiting for compression (limits the memory used by content copies).</summary>
    private static readonly int MaxPending = Math.Clamp(Environment.ProcessorCount, 1, 8);
    private static readonly bool ParallelCompression = Environment.ProcessorCount > 1;

    /// <summary>Tests only: compression on the current thread (for comparison with the parallel one).</summary>
    [ThreadStatic]
    internal static bool ForceSequential;

    /// <summary>
    /// A stream compressed in the background. Objects are still written to the file in EXACTLY the call order:
    /// every other write first flushes the waiting streams, so the PDF is byte-identical to the sequential one.
    /// </summary>
    private sealed class PendingStream(PdfRef reference, ByteBuffer data, byte[] extraEntries, CompressionLevel level)
    {
        public readonly PdfRef Reference = reference;
        public readonly byte[] ExtraEntries = extraEntries;
        public int State; // 0 = waiting, 1 = running, 2 = done
        public ByteBuffer? Compressed;
        public ExceptionDispatchInfo? Error;

        public ByteBuffer Data => data;

        public void TryRun()
        {
            if (Interlocked.CompareExchange(ref State, 1, 0) != 0)
                return;
            try
            {
                var target = new ByteBuffer(Math.Max(4096, data.Length / 2));
                using (var z = new ZLibStream(new ByteBufferStream(target), level, leaveOpen: false))
                    z.Write(data.WrittenSpan);
                Compressed = target;
            }
            catch (Exception e)
            {
                Error = ExceptionDispatchInfo.Capture(e);
            }
            lock (this)
            {
                State = 2;
                Monitor.PulseAll(this);
            }
        }

        public void Wait()
        {
            TryRun(); // not started on a worker thread: run it now, without waiting in the thread pool queue
            if (Volatile.Read(ref State) == 2)
                return;
            lock (this)
            {
                while (State != 2)
                    Monitor.Wait(this);
            }
        }

        public void Release()
        {
            data.Dispose();
            Compressed?.Dispose();
            Compressed = null;
        }
    }

    /// <summary>The first large streams are compressed inline: for a 1–2 page document the hand-off costs more than it saves.</summary>
    private const int InlineStreams = 2;
    private int _largeStreams;

    private readonly Queue<PendingStream> _pending = new();

    private readonly Stream _output;
    private readonly ByteBuffer _out = new(FlushThreshold + 16 * 1024);
    private readonly CompressionLevel _compression;
    private ByteBuffer? _scratch;
    private long _flushed;
    // index = object number; 0 = not written yet; > 0 = position in the file;
    // < 0 = in an object stream: -(ObjStm object number << 16 | index), InObjectStreamPending until the ObjStm is written.
    private long[] _offsets = new long[256];
    private int _nextNumber = 1;
    private int _openObject;
    private bool _finished;

    // Object streams (PDF 1.5): objects without a stream are collected and written compressed, ObjectsPerStream at a time.
    private const int ObjectsPerStream = 100;
    private const long InObjectStreamPending = long.MinValue;
    private readonly bool _objectStreams;
    private ByteBuffer? _objectStream;
    private readonly List<(int Number, int Offset)> _objectStreamEntries = [];
    private int _objectStart; // position of "N 0 obj" of the open object in _out
    private int _bodyStart;   // position of the body of the open object in _out
    private bool _currentIsStream;

    /// <param name="output">Output; must support writing. It is not closed.</param>
    /// <param name="compression"><see cref="CompressionLevel.NoCompression"/> disables Flate.</param>
    /// <param name="objectStreams">
    /// Objects without a stream (pages, links, fonts, …) go into compressed object streams, and the xref table
    /// becomes an xref stream (PDF 1.5). Not used without compression (there are no savings).
    /// </param>
    public PdfWriter(Stream output, CompressionLevel compression, bool objectStreams = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
            throw new ArgumentException("The output stream must support writing.", nameof(output));

        _output = output;
        _compression = compression;
        _objectStreams = objectStreams && compression != CompressionLevel.NoCompression;
    }

    /// <summary>Buffer for writing the content of the current object directly.</summary>
    public ByteBuffer Out => _out;

    /// <summary>Absolute position in the output file (after writing out the streams waiting for compression).</summary>
    public long Position
    {
        get
        {
            Drain();
            return _flushed + _out.Length;
        }
    }

    public int ObjectCount => _nextNumber - 1;

    public bool CompressionEnabled => _compression != CompressionLevel.NoCompression;

    public void WriteHeader(string version = "1.7")
    {
        _out.Write("%PDF-"u8);
        _out.WriteAscii(version);
        // A comment with 4 bytes > 127 tells tools that the file is binary.
        _out.Write([(byte)'\n', (byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);
    }

    /// <summary>Reserves an object number; the object can be written later (e.g. /Pages at the end).</summary>
    public PdfRef Allocate()
    {
        var number = _nextNumber++;
        if (number >= _offsets.Length)
            Array.Resize(ref _offsets, _offsets.Length * 2);
        return new PdfRef(number);
    }

    public void BeginObject(PdfRef reference)
    {
        if (_openObject != 0)
            throw new InvalidOperationException($"Object {_openObject} is not closed.");
        if (reference.Number <= 0 || reference.Number >= _nextNumber)
            throw new ArgumentOutOfRangeException(nameof(reference), "The object was not allocated by this writer.");
        if (_offsets[reference.Number] != 0)
            throw new InvalidOperationException($"Object {reference.Number} has already been written.");

        Drain();
        _offsets[reference.Number] = _flushed + _out.Length;
        _openObject = reference.Number;
        _objectStart = _out.Length;
        _out.WriteInt(reference.Number);
        _out.Write(" 0 obj\n"u8);
        _bodyStart = _out.Length;
    }

    public void EndObject()
    {
        if (_openObject == 0)
            throw new InvalidOperationException("There is no open object.");
        var number = _openObject;
        _openObject = 0;
        if (_objectStreams && !_currentIsStream)
        {
            // The object body moves from the output into the object stream (the output is not flushed before EndObject).
            _objectStream ??= new ByteBuffer(32 * 1024);
            if (_objectStreamEntries.Count > 0)
                _objectStream.Write((byte)'\n');
            _objectStreamEntries.Add((number, _objectStream.Length));
            _objectStream.Write(_out.WrittenSpan[_bodyStart..]);
            _out.Truncate(_objectStart);
            _offsets[number] = InObjectStreamPending;
            if (_objectStreamEntries.Count >= ObjectsPerStream)
                WriteObjectStream();
            return;
        }
        _currentIsStream = false;
        _out.Write("\nendobj\n"u8);
        FlushIfNeeded();
    }

    /// <summary>Writes the collected objects as a single compressed <c>/Type/ObjStm</c>.</summary>
    private void WriteObjectStream()
    {
        if (_objectStreamEntries.Count == 0)
            return;
        var reference = Allocate();
        using var data = new ByteBuffer(_objectStream!.Length + _objectStreamEntries.Count * 12);
        for (var i = 0; i < _objectStreamEntries.Count; i++)
        {
            var (number, offset) = _objectStreamEntries[i];
            data.WriteInt(number);
            data.Write((byte)' ');
            data.WriteInt(offset);
            data.Write((byte)' ');
            _offsets[number] = -(((long)reference.Number << 16) | (long)i);
        }
        var first = data.Length;
        data.Write(_objectStream.WrittenSpan);

        var extra = new ByteBuffer(64);
        try
        {
            extra.Write("/Type/ObjStm/N "u8);
            extra.WriteInt(_objectStreamEntries.Count);
            extra.Write("/First "u8);
            extra.WriteInt(first);
            _objectStreamEntries.Clear();
            _objectStream.Clear();
            WriteStream(reference, data.WrittenSpan, extra.WrittenSpan);
        }
        finally
        {
            extra.Dispose();
        }
    }

    /// <summary>
    /// Writes a complete stream object. <paramref name="extraEntries"/> are additional dictionary entries
    /// (e.g. <c>/Length1 1234</c>) without <c>&lt;&lt; &gt;&gt;</c>; /Length and /Filter are added by the writer.
    /// Compression is skipped if it does not reduce the data.
    /// </summary>
    public void WriteStream(PdfRef reference, ReadOnlySpan<byte> data, ReadOnlySpan<byte> extraEntries = default, bool compress = true)
    {
        if (compress && CompressionEnabled && ParallelCompression && !ForceSequential && data.Length >= ParallelCompressionThreshold
            && ++_largeStreams > InlineStreams && ThreadPool.PendingWorkItemCount <= Environment.ProcessorCount)
        {
            Enqueue(reference, data, extraEntries);
            return;
        }

        var payload = data;
        var deflated = false;
        if (compress && CompressionEnabled && data.Length > 0)
        {
            var compressed = Compress(data);
            if (compressed.Length < data.Length)
            {
                payload = compressed;
                deflated = true;
            }
        }

        BeginObject(reference);
        WriteStreamBody(payload, deflated, extraEntries);
    }

    /// <summary>A stream that is already Flate-compressed (with this writer's level).</summary>
    public void WriteCompressedStream(PdfRef reference, ReadOnlySpan<byte> compressed, ReadOnlySpan<byte> extraEntries)
    {
        BeginObject(reference);
        WriteStreamBody(compressed, deflated: true, extraEntries);
    }

    public CompressionLevel Level => _compression;

    private void WriteStreamBody(ReadOnlySpan<byte> payload, bool deflated, ReadOnlySpan<byte> extraEntries)
    {
        _currentIsStream = true;
        _out.Write("<</Length "u8);
        _out.WriteInt(payload.Length);
        if (deflated)
            _out.Write("/Filter/FlateDecode"u8);
        _out.Write(extraEntries);
        _out.Write(">>\nstream\n"u8);
        _out.Write(payload);
        _out.Write("\nendstream"u8);
        EndObject();
    }

    private void Enqueue(PdfRef reference, ReadOnlySpan<byte> data, ReadOnlySpan<byte> extraEntries)
    {
        if (_openObject != 0)
            throw new InvalidOperationException($"Object {_openObject} is not closed.");
        if (reference.Number <= 0 || reference.Number >= _nextNumber)
            throw new ArgumentOutOfRangeException(nameof(reference), "The object was not allocated by this writer.");
        if (_offsets[reference.Number] != 0)
            throw new InvalidOperationException($"Object {reference.Number} has already been written.");

        while (_pending.Count >= MaxPending)
            WriteOldestPending();

        var copy = new ByteBuffer(data.Length); // the caller may reuse its buffer immediately
        copy.Write(data);
        var job = new PendingStream(reference, copy, extraEntries.ToArray(), _compression);
        _pending.Enqueue(job);
        ThreadPool.UnsafeQueueUserWorkItem(static j => j.TryRun(), job, preferLocal: false);
    }

    /// <summary>Writes out all waiting streams, in the order they were submitted.</summary>
    private void Drain()
    {
        while (_pending.Count > 0)
            WriteOldestPending();
    }

    private void WriteOldestPending()
    {
        var job = _pending.Peek();
        job.Wait();
        _pending.Dequeue();
        try
        {
            job.Error?.Throw();
            var deflated = job.Compressed!.Length < job.Data.Length;
            var payload = deflated ? job.Compressed.WrittenSpan : job.Data.WrittenSpan;
            _offsets[job.Reference.Number] = _flushed + _out.Length;
            _openObject = job.Reference.Number;
            _out.WriteInt(job.Reference.Number);
            _out.Write(" 0 obj\n"u8);
            WriteStreamBody(payload, deflated, job.ExtraEntries);
        }
        finally
        {
            job.Release();
        }
    }

    /// <summary>
    /// A stream whose data is already encoded (e.g. JPEG → <c>/Filter/DCTDecode</c>, PNG IDAT → FlateDecode
    /// with a predictor): written without any processing; the filter and other entries are supplied by the caller.
    /// </summary>
    public void WriteEncodedStream(PdfRef reference, ReadOnlySpan<byte> data, ReadOnlySpan<byte> entries)
    {
        BeginObject(reference);
        _currentIsStream = true; // only after BeginObject (it may write out waiting streams)
        _out.Write("<</Length "u8);
        _out.WriteInt(data.Length);
        _out.Write(entries);
        _out.Write(">>\nstream\n"u8);
        _out.Write(data);
        _out.Write("\nendstream"u8);
        EndObject();
    }

    /// <summary>Flate (zlib) compression into an internal buffer; the result is valid until the next call.</summary>
    internal ReadOnlySpan<byte> Compress(ReadOnlySpan<byte> data)
    {
        _scratch ??= new ByteBuffer(64 * 1024);
        _scratch.Clear();
        using (var z = new ZLibStream(new ByteBufferStream(_scratch), _compression, leaveOpen: false))
            z.Write(data);
        return _scratch.WrittenSpan;
    }

    /// <summary>Xref table + trailer + <c>%%EOF</c>, then everything goes to the output stream.</summary>
    public void Finish(PdfRef root, PdfRef info, ReadOnlySpan<byte> documentId)
    {
        if (_finished)
            throw new InvalidOperationException("The PDF is already finished.");
        if (_openObject != 0)
            throw new InvalidOperationException($"Object {_openObject} is not closed.");

        WriteObjectStream();
        Drain();
        for (var n = 1; n < _nextNumber; n++)
            if (_offsets[n] == 0)
                throw new InvalidOperationException($"Object {n} was allocated but never written.");

        if (_objectStreams)
        {
            FinishWithXrefStream(root, info, documentId);
            return;
        }

        var xrefOffset = Position;
        _out.Write("xref\n0 "u8);
        _out.WriteInt(_nextNumber);
        _out.Write("\n0000000000 65535 f\r\n"u8);
        for (var n = 1; n < _nextNumber; n++)
        {
            // Every entry is exactly 20 bytes long (ISO 32000-1, 7.5.4).
            _out.WritePadded(_offsets[n], 10);
            _out.Write(" 00000 n\r\n"u8);
            FlushIfNeeded();
        }

        _out.Write("trailer\n<</Size "u8);
        _out.WriteInt(_nextNumber);
        _out.Write("/Root "u8);
        _out.WriteRef(root);
        if (!info.IsNull)
        {
            _out.Write("/Info "u8);
            _out.WriteRef(info);
        }
        if (!documentId.IsEmpty)
        {
            _out.Write("/ID["u8);
            _out.WriteHexString(documentId);
            _out.WriteHexString(documentId);
            _out.Write((byte)']');
        }
        _out.Write(">>\nstartxref\n"u8);
        _out.WriteInt(xrefOffset);
        _out.Write("\n%%EOF\n"u8);

        Flush();
        _finished = true;
    }

    /// <summary>
    /// Xref stream (ISO 32000-1, 7.5.8) instead of a table: binary entries <c>[type, field 2, field 3]</c>, compressed;
    /// type 1 = position in the file, type 2 = object in an object stream (ObjStm number, index).
    /// </summary>
    private void FinishWithXrefStream(PdfRef root, PdfRef info, ReadOnlySpan<byte> documentId)
    {
        var reference = Allocate();
        var size = _nextNumber;
        var xrefOffset = _flushed + _out.Length;
        _offsets[reference.Number] = xrefOffset;

        var max = 0L;
        for (var n = 1; n < size; n++)
            max = Math.Max(max, _offsets[n] > 0 ? _offsets[n] : -_offsets[n] >> 16);
        var width = 1;
        while (width < 8 && max >= 1L << (8 * width))
            width++;

        using var table = new ByteBuffer(size * (width + 3));
        WriteXrefRow(table, 0, 0, width, 0xFFFF); // object 0: free, generation 65535
        for (var n = 1; n < size; n++)
        {
            var value = _offsets[n];
            if (value > 0)
                WriteXrefRow(table, 1, value, width, 0);
            else
                WriteXrefRow(table, 2, -value >> 16, width, (int)(-value & 0xFFFF));
        }

        using var entries = new ByteBuffer(256);
        entries.Write("/Type/XRef/Size "u8);
        entries.WriteInt(size);
        entries.Write("/W[1 "u8);
        entries.WriteInt(width);
        entries.Write(" 2]/Root "u8);
        entries.WriteRef(root);
        if (!info.IsNull)
        {
            entries.Write("/Info "u8);
            entries.WriteRef(info);
        }
        if (!documentId.IsEmpty)
        {
            entries.Write("/ID["u8);
            entries.WriteHexString(documentId);
            entries.WriteHexString(documentId);
            entries.Write((byte)']');
        }

        // Synchronously and at the exactly computed position (the xref stream also contains its own position).
        var compressed = Compress(table.WrittenSpan);
        _offsets[reference.Number] = 0;
        BeginObject(reference);
        if (_offsets[reference.Number] != xrefOffset)
            throw new InvalidOperationException("The xref stream position has changed.");
        WriteStreamBody(compressed, deflated: true, entries.WrittenSpan);

        _out.Write("startxref\n"u8);
        _out.WriteInt(xrefOffset);
        _out.Write("\n%%EOF\n"u8);
        Flush();
        _finished = true;
    }

    private static void WriteXrefRow(ByteBuffer table, byte type, long field2, int width, int field3)
    {
        table.Write(type);
        for (var shift = 8 * (width - 1); shift >= 0; shift -= 8)
            table.Write((byte)(field2 >> shift));
        table.Write((byte)(field3 >> 8));
        table.Write((byte)field3);
    }

    private void FlushIfNeeded()
    {
        if (_out.Length >= FlushThreshold)
            Flush();
    }

    private void Flush()
    {
        if (_out.Length == 0)
            return;
        _output.Write(_out.WrittenSpan);
        _flushed += _out.Length;
        _out.Clear();
    }

    public void Dispose()
    {
        // Aborted document (exception): background jobs must finish before the buffers are returned to the pool.
        while (_pending.TryDequeue(out var job))
        {
            job.Wait();
            job.Release();
        }
        _out.Dispose();
        _scratch?.Dispose();
    }
}
