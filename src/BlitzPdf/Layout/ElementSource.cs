using System.Runtime.ExceptionServices;

namespace BlitzPdf.Layout;

/// <summary>
/// Children of a column or cells of a table. Small lists are plain arrays, while large ones (≥ <see cref="LazyThreshold"/>)
/// are built LAZILY in chunks: a chunk is built only when the layout requests it, the following chunks are built
/// ahead on other threads (build = text shaping, overlapping with layout), and chunks the layout has
/// passed are released. A 1,000-page document thus keeps about ten chunks in memory
/// instead of all elements. The build is deterministic, so the PDF is byte-identical to an eager build.
/// </summary>
internal abstract class ElementSource
{
    /// <summary>From this many elements on, the list is built lazily.</summary>
    public const int LazyThreshold = 128;

    /// <summary>Tests only: builds everything immediately on the current thread (comparing lazy and eager builds).</summary>
    [ThreadStatic]
    internal static bool ForceEager;

    public abstract int Count { get; }

    public abstract Element this[int index] { get; }

    /// <summary>Resets all currently built elements (unbuilt ones are in their initial state anyway).</summary>
    public abstract void ResetBuilt();

    /// <summary>The layout will no longer request elements below <paramref name="index"/>: they can be released.</summary>
    public virtual void ReleaseBefore(int index) { }

    /// <summary>Applies the action to built elements and to all that are yet to be built.</summary>
    public abstract void ForEach(Action<Element> action);

    public static ElementSource From(IReadOnlyList<Element> items) => new EagerElementSource(items);

    public static ElementSource Create(int count, Func<int, Element> build)
    {
        if (count < LazyThreshold || ForceEager)
        {
            var items = new Element[count];
            for (var i = 0; i < items.Length; i++)
                items[i] = build(i);
            return new EagerElementSource(items);
        }
        return new LazyElementSource(count, build);
    }
}

internal sealed class EagerElementSource(IReadOnlyList<Element> items) : ElementSource
{
    public override int Count => items.Count;

    public override Element this[int index] => items[index];

    public override void ResetBuilt()
    {
        for (var i = 0; i < items.Count; i++)
            items[i].Reset();
    }

    public override void ForEach(Action<Element> action)
    {
        for (var i = 0; i < items.Count; i++)
            action(items[i]);
    }
}

internal sealed class LazyElementSource : ElementSource
{
    internal const int ChunkSize = 64;

    /// <summary>How many chunks ahead are built on other threads.</summary>
    private static readonly int Ahead = Math.Clamp(Environment.ProcessorCount - 1, 0, 6);

    private readonly int _count;
    private readonly Func<int, Element> _build;
    private readonly Chunk?[] _chunks;
    private volatile Action<Element>? _afterBuild;

    // Fast path: the chunk the layout accessed last.
    private int _lastChunk = -1;
    private Element[]? _lastItems;

    private sealed class Chunk(int number)
    {
        public readonly int Number = number;
        public int State; // 0 = pending, 1 = building, 2 = done
        public Element[]? Items;
        public ExceptionDispatchInfo? Error;
    }

    public LazyElementSource(int count, Func<int, Element> build)
    {
        _count = count;
        _build = build;
        _chunks = new Chunk?[(count + ChunkSize - 1) / ChunkSize];
    }

    public override int Count => _count;

    public override Element this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
            var number = index / ChunkSize;
            if (number != _lastChunk)
            {
                Prefetch(number);
                _lastItems = Wait(_chunks[number] ??= new Chunk(number));
                _lastChunk = number;
            }
            return _lastItems![index - number * ChunkSize];
        }
    }

    public override void ResetBuilt()
    {
        foreach (var chunk in _chunks)
        {
            if (chunk is { State: not 0 } && Wait(chunk) is { } items)
                foreach (var item in items)
                    item.Reset();
        }
    }

    public override void ReleaseBefore(int index)
    {
        // Only finished chunks entirely below the index; accessing them again would (deterministically) rebuild them.
        for (var number = index / ChunkSize - 1; number >= 0 && _chunks[number] is { State: 2 }; number--)
            _chunks[number] = null;
        if (_lastChunk >= 0 && _chunks[_lastChunk] is null)
        {
            _lastChunk = -1;
            _lastItems = null;
        }
    }

    public override void ForEach(Action<Element> action)
    {
        foreach (var chunk in _chunks)
            if (chunk is { State: not 0 })
                foreach (var item in Wait(chunk))
                    action(item);
        var previous = _afterBuild;
        _afterBuild = previous is null ? action : previous + action;
    }

    private void Prefetch(int number)
    {
        var last = Math.Min(_chunks.Length - 1, number + Ahead);
        for (var next = number + 1; next <= last; next++)
        {
            if (_chunks[next] is not null)
                continue;
            var chunk = _chunks[next] = new Chunk(next);
            ThreadPool.UnsafeQueueUserWorkItem(static state => state.Source.TryBuild(state.Chunk), (Source: this, Chunk: chunk), preferLocal: false);
        }
    }

    /// <summary>Builds the chunk if nobody has started building it yet (worker thread or layout thread, whichever comes first).</summary>
    private void TryBuild(Chunk chunk)
    {
        if (Interlocked.CompareExchange(ref chunk.State, 1, 0) != 0)
            return;
        Element[]? items = null;
        ExceptionDispatchInfo? error = null;
        try
        {
            var start = chunk.Number * ChunkSize;
            items = new Element[Math.Min(ChunkSize, _count - start)];
            var after = _afterBuild;
            for (var i = 0; i < items.Length; i++)
            {
                items[i] = _build(start + i);
                after?.Invoke(items[i]);
            }
        }
        catch (Exception e)
        {
            // The error reaches the caller only when the layout gets to the chunk (as in a sequential build).
            error = ExceptionDispatchInfo.Capture(e);
        }
        lock (chunk)
        {
            chunk.Items = items;
            chunk.Error = error;
            chunk.State = 2;
            Monitor.PulseAll(chunk);
        }
    }

    private Element[] Wait(Chunk chunk)
    {
        TryBuild(chunk); // if no worker thread has started yet: build immediately, without waiting in the queue
        if (Volatile.Read(ref chunk.State) != 2)
        {
            lock (chunk)
            {
                while (chunk.State != 2)
                    Monitor.Wait(chunk);
            }
        }
        chunk.Error?.Throw();
        return chunk.Items!;
    }
}
