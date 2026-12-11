#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotnetEventBus.Models;
using Microsoft.Extensions.Logging;

namespace DotnetEventBus.Services;

/// <summary>
/// Publishes events in batches for improved throughput.
/// Collects events and flushes them according to size or time triggers.
/// A background timer flushes buffered events once the flush interval has elapsed since the last flush,
/// even when no further events arrive. Dispose the publisher to stop the timer and deliver remaining events.
/// Why: Reduces per-event overhead and improves system throughput significantly.
///
/// Error handling semantics:
/// - Each event in a batch is processed independently; a handler throwing for one
///   event does not prevent the remaining events from being processed.
/// - Use <see cref="SetFlushHandlerWithResult"/> to receive a per-event
///   <see cref="BatchPublishResult"/> that lists which events succeeded and which failed.
/// - Failed events are NOT automatically moved to a dead letter queue by this class;
///   inspect <see cref="BatchPublishResult.FailedEvents"/> and handle them explicitly.
/// </summary>
public sealed class BatchEventPublisher : IAsyncDisposable
{
    // Upper bound on the timer period so PeriodicTimer accepts very long flush intervals.
    // Each tick re-checks the elapsed time, so a shorter period never flushes early.
    private static readonly TimeSpan MaxTimerPeriod = TimeSpan.FromMinutes(1);

    private readonly ILogger<BatchEventPublisher> _logger;
    private readonly List<EventEnvelope> _buffer = [];
    private readonly int _batchSize;
    private readonly TimeSpan _flushInterval;
    private DateTime _lastFlushTime = DateTime.UtcNow;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _flushSemaphore = new(1, 1);
    private readonly PeriodicTimer? _flushTimer;
    private readonly CancellationTokenSource? _timerCts;
    private readonly Task _timerTask = Task.CompletedTask;
    private int _disposed;
    private int _noHandlerLogged;
    private Func<EventBatch, Task>? _flushHandler;
    private Func<EventEnvelope, Task<EventBatchItemResult>>? _perEventHandler;

    public BatchEventPublisher(
        ILogger<BatchEventPublisher> logger,
        int batchSize = 100,
        TimeSpan? flushInterval = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (batchSize <= 0)
            throw new ArgumentException("Batch size must be positive", nameof(batchSize));

        _batchSize = batchSize;
        _flushInterval = flushInterval ?? TimeSpan.FromSeconds(10);

        // A zero or negative interval flushes on every add, so no timer is needed.
        if (_flushInterval > TimeSpan.Zero)
        {
            _flushTimer = new PeriodicTimer(_flushInterval < MaxTimerPeriod ? _flushInterval : MaxTimerPeriod);
            _timerCts = new CancellationTokenSource();
            _timerTask = RunFlushTimerAsync(_flushTimer, _timerCts.Token);
        }
    }

    /// <summary>
    /// Sets the handler that processes batches as a whole.
    /// </summary>
    public void SetFlushHandler(Func<EventBatch, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _flushHandler = handler;
    }

    /// <summary>
    /// Sets a per-event handler used to process each event individually with error isolation.
    /// The returned <see cref="EventBatchItemResult"/> is aggregated into a
    /// <see cref="BatchPublishResult"/> that is emitted via <paramref name="onBatchComplete"/>.
    /// Unlike <see cref="SetFlushHandler"/>, a failure in one event does not stop the rest.
    /// </summary>
    public void SetFlushHandlerWithResult(
        Func<EventEnvelope, Task<EventBatchItemResult>> handler,
        Action<BatchPublishResult>? onBatchComplete = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _perEventHandler = handler;
        _onBatchComplete = onBatchComplete;
    }

    private Action<BatchPublishResult>? _onBatchComplete;

    /// <summary>
    /// Adds an event to the batch buffer.
    /// Automatically flushes if batch is full or interval has passed.
    /// </summary>
    public async Task<bool> AddEventAsync(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (!envelope.IsValid())
        {
            _logger.LogWarning("Invalid event envelope provided");
            return false;
        }

        bool shouldFlush;

        lock (_lock)
        {
            _buffer.Add(envelope);

            // Check if we should flush
            shouldFlush = _buffer.Count >= _batchSize ||
                          (DateTime.UtcNow - _lastFlushTime) >= _flushInterval;
        }

        if (shouldFlush)
        {
            // Flushed inline (outside the lock) rather than fire-and-forget: a detached
            // Task.Run left callers with no way to observe completion or failure, so
            // AddEventAsync could return before the flush handler ran (or ever finished),
            // and any exception it threw became an unobserved task exception instead of
            // propagating to the caller.
            await FlushBufferAsync();
        }

        return true;
    }

    /// <summary>
    /// Adds multiple events to the batch.
    /// </summary>
    public async Task AddEventsAsync(IEnumerable<EventEnvelope> envelopes)
    {
        ArgumentNullException.ThrowIfNull(envelopes);

        foreach (var envelope in envelopes)
        {
            if (envelope is null)
            {
                throw new ArgumentException("Collection cannot contain null elements.", nameof(envelopes));
            }

            await AddEventAsync(envelope);
        }
    }

    /// <summary>
    /// Flushes all buffered events immediately.
    /// Events stay buffered if no flush handler is configured. Waits for any flush already in progress.
    /// </summary>
    public Task FlushAsync() => FlushBufferAsync();

    /// <summary>
    /// Stops the background flush timer and flushes any events still buffered.
    /// Events are not dropped when no flush handler is configured; they remain buffered.
    /// Exceptions thrown by the flush handler propagate to the caller. Safe to call more than once.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_timerCts is not null)
        {
            _timerCts.Cancel();
            await _timerTask;
            _flushTimer!.Dispose();
            _timerCts.Dispose();
        }

        await FlushAsync();
    }

    /// <summary>
    /// Gets the current number of buffered events.
    /// </summary>
    public int GetBufferSize()
    {
        lock (_lock)
        {
            return _buffer.Count;
        }
    }

    /// <summary>
    /// Gets statistics about the publisher.
    /// </summary>
    public BatchPublisherStats GetStats()
    {
        lock (_lock)
        {
            return new BatchPublisherStats
            {
                BufferedEventCount = _buffer.Count,
                BufferedEventSize = _buffer.Count,
                LastFlushTime = _lastFlushTime
            };
        }
    }

    public override string ToString()
    {
        var stats = GetStats();
        return $"BatchEventPublisher {{ BufferedEventCount = {stats.BufferedEventCount}, BufferedEventSize = {stats.BufferedEventSize}, LastFlushTime = {stats.LastFlushTime} }}";
    }

    /// <summary>
    /// Flushes the buffer under <see cref="_flushSemaphore"/> so flushes never overlap and keep their order.
    /// When <paramref name="onlyWhenIntervalElapsed"/> is true, flushes only if the interval has passed since the last flush.
    /// </summary>
    private async Task FlushBufferAsync(bool onlyWhenIntervalElapsed = false)
    {
        await _flushSemaphore.WaitAsync();
        try
        {
            bool due;
            lock (_lock)
            {
                due = _buffer.Count > 0 &&
                      (!onlyWhenIntervalElapsed || (DateTime.UtcNow - _lastFlushTime) >= _flushInterval);
            }

            if (!due)
                return;

            if (_flushHandler is null && _perEventHandler is null)
            {
                // Keep the events buffered so they are delivered once a handler is set. Log once, not on every tick.
                if (Interlocked.Exchange(ref _noHandlerLogged, 1) == 0)
                    _logger.LogWarning("No flush handler configured for batch publisher; events stay buffered until one is set");
                return;
            }

            EventBatch batch;
            lock (_lock)
            {
                batch = new EventBatch { Events = new List<EventEnvelope>(_buffer) };
                _buffer.Clear();
                _lastFlushTime = DateTime.UtcNow;
            }

            await FlushBatchAsync(batch);
        }
        finally
        {
            _flushSemaphore.Release();
        }
    }

    private async Task RunFlushTimerAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                try
                {
                    await FlushBufferAsync(onlyWhenIntervalElapsed: true);
                }
                catch (Exception ex)
                {
                    // Keep the timer running so later ticks can still flush.
                    _logger.LogError(ex, "Timer-triggered batch flush failed");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped by DisposeAsync.
        }
    }

    private async Task FlushBatchAsync(EventBatch batch)
    {
        if (_perEventHandler is not null)
        {
            await FlushBatchWithResultAsync(batch);
            return;
        }

        try
        {
            _logger.LogInformation("Flushing batch with {Count} events", batch.Events.Count);
            await _flushHandler!(batch);
            _logger.LogInformation("Batch flush completed successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Batch flush failed for {Count} events", batch.Events.Count);
            throw;
        }
    }

    private async Task FlushBatchWithResultAsync(EventBatch batch)
    {
        _logger.LogInformation("Flushing batch with {Count} events (per-event mode)", batch.Events.Count);

        var result = new BatchPublishResult { BatchId = batch.BatchId };

        foreach (var envelope in batch.Events)
        {
            try
            {
                var itemResult = await _perEventHandler!(envelope);
                result.EventResults.Add(itemResult);
                if (itemResult.Success)
                    result.SucceededCount++;
                else
                    result.FailedCount++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Handler threw while processing event {EventId} ({EventType})",
                    envelope.EventId, envelope.EventType);
                result.EventResults.Add(new EventBatchItemResult
                {
                    EventId = envelope.EventId,
                    EventType = envelope.EventType,
                    Success = false,
                    Exception = ex,
                    ErrorMessage = ex.Message
                });
                result.FailedCount++;
            }
        }

        _logger.LogInformation(
            "Batch {BatchId} flush complete: {Succeeded} succeeded, {Failed} failed",
            batch.BatchId, result.SucceededCount, result.FailedCount);

        _onBatchComplete?.Invoke(result);
    }
}

/// <summary>
/// Statistics about batch publisher state.
/// </summary>
public sealed class BatchPublisherStats
{
    public int BufferedEventCount { get; set; }
    public int BufferedEventSize { get; set; }
    public DateTime LastFlushTime { get; set; }
}

/// <summary>
/// Result of publishing a single event inside a batch.
/// </summary>
public sealed class EventBatchItemResult
{
    public string? EventId { get; set; }
    public string? EventType { get; set; }
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public Exception? Exception { get; set; }
}

/// <summary>
/// Aggregated result of processing one flushed batch.
/// Includes per-event results so callers can inspect exactly which events failed
/// and decide whether to retry or send them to a dead letter store.
/// </summary>
public sealed class BatchPublishResult
{
    public string? BatchId { get; set; }
    public int SucceededCount { get; set; }
    public int FailedCount { get; set; }
    public bool AllSucceeded => FailedCount == 0;
    public List<EventBatchItemResult> EventResults { get; set; } = [];

    /// <summary>
    /// Returns only the results for events that failed.
    /// </summary>
    public IEnumerable<EventBatchItemResult> FailedEvents =>
        EventResults.Where(r => !r.Success);
}
