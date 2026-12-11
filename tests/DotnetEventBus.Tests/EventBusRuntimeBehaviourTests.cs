#nullable enable

using System.Collections.Concurrent;
using DotnetEventBus.Configuration;
using DotnetEventBus.Repositories;
using DotnetEventBus.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DotnetEventBus.Tests;

/// <summary>
/// Runtime behaviour of <see cref="EventBus"/>: handler timeouts, concurrency limits, sequential ordering,
/// subscription disposal, subscription listing and dead lettering.
/// </summary>
public sealed class EventBusRuntimeBehaviourTests
{
    [Fact]
    public async Task PublishAsync_WhenDefaultHandlerTimeoutElapses_CancelsHandlerTokenAndReportsHandlerAsFailed()
    {
        // Arrange
        var attempts = 0;
        var cancelledAttempts = 0;
        var bus = CreateBus(new EventBusOptions
        {
            DefaultHandlerTimeout = TimeSpan.FromMilliseconds(50),
            MaxRetryAttempts = 1,
            RetryDelay = TimeSpan.FromMilliseconds(1)
        });

        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                Interlocked.Increment(ref attempts);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    Interlocked.Increment(ref cancelledAttempts);
                    throw;
                }
            },
            handlerName: "SlowHandler");

        // Act
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.Equal(2, attempts);
        Assert.Equal(attempts, cancelledAttempts);
        Assert.Equal(new[] { "SlowHandler" }, result.FailedHandlerNames);
        Assert.Empty(result.SuccessfulHandlers);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task PublishAsync_WithMaxConcurrentHandlersTwo_NeverRunsMoreThanTwoHandlersAtOnce()
    {
        // Arrange
        const int handlerCount = 5;
        var bus = CreateBus(new EventBusOptions
        {
            AllowParallelHandling = true,
            MaxConcurrentHandlers = 2,
            MaxRetryAttempts = 0
        });

        var running = 0;
        var peak = 0;
        var entered = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var twoEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        for (var i = 0; i < handlerCount; i++)
        {
            bus.Subscribe<TestEvent>(
                async (e, ct) =>
                {
                    RecordPeak(ref peak, Interlocked.Increment(ref running));
                    if (Interlocked.Increment(ref entered) == 2)
                        twoEntered.TrySetResult();

                    await gate.Task;
                    Interlocked.Decrement(ref running);
                },
                handlerName: $"Parallel{i}");
        }

        // Act
        var publishTask = bus.PublishAsync(new TestEvent());
        await twoEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Give a third handler time to start if the limiter were not enforced.
        await Task.Delay(100);
        var enteredWhileGated = Volatile.Read(ref entered);
        gate.SetResult();
        var result = await publishTask;

        // Assert
        Assert.Equal(2, enteredWhileGated);
        Assert.Equal(2, Volatile.Read(ref peak));
        Assert.Equal(handlerCount, result.HandlersInvoked);
    }

    [Fact]
    public async Task PublishAsync_WithParallelHandlingDisabled_RunsHandlersOneAtATimeInPriorityOrder()
    {
        // Arrange
        var bus = CreateBus(new EventBusOptions { AllowParallelHandling = false });
        var log = new ConcurrentQueue<string>();
        var running = 0;
        var peak = 0;

        foreach (var (name, priority) in new[] { ("Low", 0), ("High", 100), ("Middle", 50) })
        {
            var handlerName = name;
            bus.Subscribe<TestEvent>(
                async (e, ct) =>
                {
                    RecordPeak(ref peak, Interlocked.Increment(ref running));
                    log.Enqueue($"start:{handlerName}");
                    await Task.Delay(10, ct);
                    log.Enqueue($"end:{handlerName}");
                    Interlocked.Decrement(ref running);
                },
                handlerName: handlerName,
                priority: priority);
        }

        // Act
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.Equal(
            new[] { "start:High", "end:High", "start:Middle", "end:Middle", "start:Low", "end:Low" },
            log.ToArray());
        Assert.Equal(1, Volatile.Read(ref peak));
        Assert.Equal(3, result.HandlersInvoked);
    }

    [Fact]
    public async Task Dispose_OnOneSubscription_RemovesOnlyThatSubscriptionAndRepeatedDisposeLeavesOthersIntact()
    {
        // Arrange
        var bus = CreateBus(new EventBusOptions());
        var removedCalls = 0;
        var keptCalls = 0;
        var eventTypeName = typeof(TestEvent).FullName ?? nameof(TestEvent);

        var removed = bus.Subscribe<TestEvent>(
            (e, ct) =>
            {
                Interlocked.Increment(ref removedCalls);
                return Task.CompletedTask;
            },
            handlerName: "Removed");

        bus.Subscribe<TestEvent>(
            (e, ct) =>
            {
                Interlocked.Increment(ref keptCalls);
                return Task.CompletedTask;
            },
            handlerName: "Kept");

        // Act
        removed.Dispose();
        removed.Dispose();

        var remainingNames = (await bus.GetSubscriptionsAsync(eventTypeName)).ToList();
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.Equal(new[] { "Kept" }, remainingNames);
        Assert.Equal(0, Volatile.Read(ref removedCalls));
        Assert.Equal(1, Volatile.Read(ref keptCalls));
        Assert.Equal(1, result.HandlersInvoked);
    }

    [Fact]
    public async Task ClearSubscriptionsAsync_EmptiesHandlerNamesListedForEventType()
    {
        // Arrange
        var bus = CreateBus(new EventBusOptions());
        var eventTypeName = typeof(TestEvent).FullName ?? nameof(TestEvent);

        bus.Subscribe<TestEvent>(async (e, ct) => await Task.CompletedTask, handlerName: "First");
        bus.Subscribe<TestEvent>(async (e, ct) => await Task.CompletedTask, handlerName: "Second");
        Assert.Equal(2, (await bus.GetSubscriptionsAsync(eventTypeName)).Count());

        // Act
        await bus.ClearSubscriptionsAsync();
        var namesAfterClear = (await bus.GetSubscriptionsAsync(eventTypeName)).ToList();

        // Assert
        Assert.Empty(namesAfterClear);

        // The bus remains usable: a new subscription after clearing is the only one listed.
        bus.Subscribe<TestEvent>(async (e, ct) => await Task.CompletedTask, handlerName: "Third");
        Assert.Equal(new[] { "Third" }, (await bus.GetSubscriptionsAsync(eventTypeName)).ToList());
    }

    [Fact]
    public async Task PublishAsync_WhenHandlerAlwaysFails_WritesExactlyOneDeadLetterEntry()
    {
        // Arrange
        var deadLetters = new InMemoryDeadLetterRepository();
        var bus = CreateBus(
            new EventBusOptions
            {
                EnableDeadLetterQueue = true,
                MaxRetryAttempts = 2,
                RetryDelay = TimeSpan.FromMilliseconds(1)
            },
            deadLetters);

        var attempts = 0;
        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                Interlocked.Increment(ref attempts);
                await Task.CompletedTask;
                throw new InvalidOperationException("Handler always fails");
            },
            handlerName: "AlwaysFails");

        // Act
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.Equal(3, attempts);
        Assert.Equal(1, result.FailedHandlers);

        var entries = (await deadLetters.GetAllAsync()).ToList();
        var entry = Assert.Single(entries);
        Assert.Equal("AlwaysFails", entry.FailedHandlerName);
        Assert.Equal(2, entry.MaxRetryAttempts);
    }

    private static EventBus CreateBus(EventBusOptions options, IDeadLetterRepository? deadLetters = null) =>
        new(
            options: options,
            serviceProvider: new ServiceCollection().BuildServiceProvider(),
            deadLetterRepository: deadLetters);

    /// <summary>
    /// Raises <paramref name="peak"/> to <paramref name="candidate"/> if it is larger, without locking.
    /// </summary>
    private static void RecordPeak(ref int peak, int candidate)
    {
        int observed;
        do
        {
            observed = Volatile.Read(ref peak);
            if (candidate <= observed)
                return;
        }
        while (Interlocked.CompareExchange(ref peak, candidate, observed) != observed);
    }
}
