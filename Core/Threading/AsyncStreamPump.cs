#nullable enable

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace BlackStarHydra360.Core.Threading;

/// <summary>
/// Bridges a synchronous producer into an asynchronous consumer without ever blocking the producer.
/// </summary>
/// <remarks>
/// <para>The defect this replaces: the audit engine raised findings on whichever thread ran the
/// analyzer, and the streaming bridge called
/// <c>channel.Writer.WriteAsync(...).AsTask().GetAwaiter().GetResult()</c> when the bounded channel
/// was full. That parks an analyzer thread until the consumer drains a slot; under thread-pool
/// starvation the consumer cannot be scheduled while producers hold the pool, which is the classic
/// sync-over-async deadlock. It also swallowed the resulting cancellation and channel-closed
/// exceptions, so a dropped finding left no trace.</para>
/// <para>Design: <see cref="Post"/> is O(1) and never blocks — it enqueues into a concurrent queue
/// and releases a semaphore. A single pump task awaits that semaphore, drains the queue and awaits
/// the bounded channel writer, which is where backpressure is genuinely applied. The pending queue
/// is bounded by <c>maxPending</c>; exceeding it completes the stream with a fault instead of
/// growing without limit, so a stalled consumer is reported rather than absorbed.</para>
/// </remarks>
public sealed class AsyncStreamPump<T> : IAsyncDisposable
{
    /// <summary>Default channel capacity, matching the engine's stream buffer.</summary>
    public const int DefaultCapacity = 256;

    /// <summary>Default hard cap on queued items awaiting the channel.</summary>
    public const int DefaultMaxPending = 200_000;

    private readonly Channel<T> _channel;
    private readonly ConcurrentQueue<T> _pending = new();
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _cts;
    private readonly Task _pumpTask;
    private readonly int _maxPending;

    private int _pendingCount;
    private int _completed;
    private int _disposed;
    private Exception? _fault;

    /// <summary>Initializes a pump with a bounded channel and a bounded pending queue.</summary>
    /// <param name="capacity">Channel capacity; the point at which backpressure begins.</param>
    /// <param name="maxPending">Hard cap on items waiting to enter the channel.</param>
    /// <param name="cancellationToken">Cancels the pump and any pending write.</param>
    public AsyncStreamPump(
        int capacity = DefaultCapacity,
        int maxPending = DefaultMaxPending,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPending);

        if (maxPending < capacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPending),
                maxPending,
                "The pending cap must be at least the channel capacity.");
        }

        _maxPending = maxPending;
        _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true,
            AllowSynchronousContinuations = false
        });

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _pumpTask = Task.Run(PumpAsync, CancellationToken.None);
    }

    /// <summary>Gets the token linked to the caller's cancellation, for the producer to observe.</summary>
    public CancellationToken Token => _cts.Token;

    /// <summary>Gets a value indicating whether completion has been signalled.</summary>
    public bool IsCompleted => Volatile.Read(ref _completed) != 0;

    /// <summary>Gets the number of items waiting to enter the channel.</summary>
    public int PendingCount => Volatile.Read(ref _pendingCount);

    /// <summary>
    /// Enqueues one item. Non-blocking, thread-safe, and safe to call after completion (the item
    /// is then discarded, which is the only correct behaviour for a closed stream).
    /// </summary>
    public void Post(T item)
    {
        if (Volatile.Read(ref _completed) != 0)
            return;

        int pending = Interlocked.Increment(ref _pendingCount);
        if (pending > _maxPending)
        {
            Interlocked.Decrement(ref _pendingCount);
            Complete(new InvalidOperationException(string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"AsyncStreamPump pending queue exceeded {_maxPending} items; the consumer is not draining.")));
            return;
        }

        _pending.Enqueue(item);
        _signal.Release();
    }

    /// <summary>
    /// Signals that no further items will be posted. The stream completes once the queue drains,
    /// or faults with <paramref name="error"/>.
    /// </summary>
    public void Complete(Exception? error = null)
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
            return;

        _fault = error;
        _signal.Release();
    }

    /// <summary>
    /// Consumes the stream until completion, fault or cancellation.
    /// </summary>
    public async IAsyncEnumerable<T> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (T item in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            yield return item;
    }

    private async Task PumpAsync()
    {
        try
        {
            while (true)
            {
                await _signal.WaitAsync(_cts.Token).ConfigureAwait(false);

                while (_pending.TryDequeue(out T? item))
                {
                    Interlocked.Decrement(ref _pendingCount);
                    await _channel.Writer.WriteAsync(item!, _cts.Token).ConfigureAwait(false);
                }

                if (Volatile.Read(ref _completed) != 0 && _pending.IsEmpty)
                {
                    _channel.Writer.TryComplete(_fault);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _channel.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _channel.Writer.TryComplete(ex);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Complete();
        _cts.Cancel();

        try
        {
            await _pumpTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the pump was cancelled by this method.
        }

        _channel.Writer.TryComplete();
        _signal.Dispose();
        _cts.Dispose();
        GC.SuppressFinalize(this);
    }
}