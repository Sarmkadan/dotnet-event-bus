#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Xunit;
using DotnetEventBus.Services;
using DotnetEventBus.Configuration;
using DotnetEventBus.Exceptions;
using DotnetEventBus.Models;
using DotnetEventBus.Handlers;
using DotnetEventBus.Middleware;
using DotnetEventBus.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace DotnetEventBus.Tests;

/// <summary>
/// Test event class for testing purposes.
/// </summary>
public sealed class TestEvent
{
    public string Data { get; set; } = string.Empty;
    public int Value { get; set; }

    /// <summary>
    /// Returns a concise, informative representation of this event.
    /// </summary>
    public override string ToString() =>
        $"TestEvent {{ Data = {Data}, Value = {Value} }}";
}

/// <summary>
/// Test handler implementation.
/// </summary>
public sealed class TestEventHandler : EventHandlerBase<TestEvent>
{
    public int CallCount { get; set; }

    public override async Task Handle(TestEvent @event, CancellationToken cancellationToken = default)
    {
        CallCount++;
        await Task.Delay(10, cancellationToken);
    }
}

/// <summary>
/// Unit tests for the event bus.
/// </summary>
public sealed class EventBusTests
{
    private readonly ServiceCollection _services;
    private readonly IEventBus _eventBus;

    public EventBusTests()
    {
        _services = new ServiceCollection();
        _services.AddEventBus();
        var provider = _services.BuildServiceProvider();
        _eventBus = provider.GetRequiredService<IEventBus>();
    }

    [Fact]
    public async Task PublishAsync_WithValidEvent_ShouldInvokeSubscribedHandlers()
    {
        // Arrange
        var @event = new TestEvent { Data = "test", Value = 42 };
        var callCount = 0;

        _eventBus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                callCount++;
                await Task.CompletedTask;
            },
            handlerName: "TestHandler"
        );

        // Act
        var result = await _eventBus.PublishAsync(@event);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, result.HandlersInvoked);
        Assert.Equal(0, result.FailedHandlers);
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task PublishAsync_WithMultipleHandlers_ShouldInvokeAllHandlers()
    {
        // Arrange
        var @event = new TestEvent { Data = "test", Value = 42 };
        var callCount1 = 0;
        var callCount2 = 0;

        _eventBus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                callCount1++;
                await Task.CompletedTask;
            }
        );

        _eventBus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                callCount2++;
                await Task.CompletedTask;
            }
        );

        // Act
        var result = await _eventBus.PublishAsync(@event);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(2, result.HandlersInvoked);
        Assert.Equal(1, callCount1);
        Assert.Equal(1, callCount2);
    }

    [Fact]
    public async Task Subscribe_WithDelegate_ShouldReturnDisposable()
    {
        // Arrange
        var @event = new TestEvent { Data = "test", Value = 42 };
        var callCount = 0;

        // Act
        var subscription = _eventBus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                callCount++;
                await Task.CompletedTask;
            },
            handlerName: "DisposableHandler"
        );

        await _eventBus.PublishAsync(@event);
        subscription.Dispose();
        await _eventBus.PublishAsync(@event);

        // Assert
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task SubscribeSync_WithSynchronousHandler_ShouldWork()
    {
        // Arrange
        var @event = new TestEvent { Data = "test", Value = 42 };
        var callCount = 0;

        // Act
        _eventBus.SubscribeSync<TestEvent>(
            e =>
            {
                callCount++;
            },
            handlerName: "SyncHandler"
        );

        var result = await _eventBus.PublishAsync(@event);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task GetSubscriptions_WithRegisteredHandlers_ShouldReturnHandlerNames()
    {
        // Arrange
        _eventBus.Subscribe<TestEvent>(
            async (e, ct) => await Task.CompletedTask,
            handlerName: "Handler1"
        );

        _eventBus.Subscribe<TestEvent>(
            async (e, ct) => await Task.CompletedTask,
            handlerName: "Handler2"
        );

        // Act
        var subscriptions = await _eventBus.GetSubscriptionsAsync(
            typeof(TestEvent).FullName ?? typeof(TestEvent).Name
        );

        // Assert
        var subsList = subscriptions.ToList();
        Assert.Equal(2, subsList.Count);
        Assert.Contains("Handler1", subsList);
        Assert.Contains("Handler2", subsList);
    }

    [Fact]
    public async Task PublishAsync_WithPriority_ShouldExecuteInOrder()
    {
        // Arrange
        var executionOrder = new List<string>();

        _eventBus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                executionOrder.Add("Low");
                await Task.CompletedTask;
            },
            handlerName: "LowPriority",
            priority: (int)HandlerPriority.Low
        );

        _eventBus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                executionOrder.Add("High");
                await Task.CompletedTask;
            },
            handlerName: "HighPriority",
            priority: (int)HandlerPriority.High
        );

        // Act
        await _eventBus.PublishAsync(new TestEvent { Data = "test", Value = 1 });

        // Assert
        Assert.Equal("High", executionOrder[0]);
        Assert.Equal("Low", executionOrder[1]);
    }

    [Fact]
    public async Task ClearSubscriptions_ShouldRemoveAllSubscriptions()
    {
        // Arrange
        _eventBus.Subscribe<TestEvent>(async (e, ct) => await Task.CompletedTask);
        _eventBus.Subscribe<TestEvent>(async (e, ct) => await Task.CompletedTask);

        // Act
        await _eventBus.ClearSubscriptionsAsync();
        var result = await _eventBus.PublishAsync(new TestEvent { Data = "test", Value = 1 });

        // Assert
        Assert.Equal(0, result.HandlersInvoked);
    }

    [Fact]
    public void GetOptions_ShouldReturnCurrentOptions()
    {
        // Act
        var options = _eventBus.GetOptions();

        // Assert
        Assert.NotNull(options);
        Assert.True(options.AllowParallelHandling);
        Assert.Equal(3, options.MaxRetryAttempts);
    }

    [Fact]
    public async Task PublishAsync_WithHigherPriorityInterfaceHandler_ShouldRunBeforeConcreteTypeHandler()
    {
        // Arrange
        var sequentialBus = CreateSequentialBus(new EventBusOptions { AllowParallelHandling = false });
        var executionOrder = new List<string>();

        sequentialBus.Subscribe<PriorityEvent>(
            (e, ct) =>
            {
                executionOrder.Add("ConcreteLow");
                return Task.CompletedTask;
            },
            handlerName: "ConcreteLow",
            priority: 0);

        sequentialBus.Subscribe<IPriorityEvent>(
            (e, ct) =>
            {
                executionOrder.Add("InterfaceHigh");
                return Task.CompletedTask;
            },
            handlerName: "InterfaceHigh",
            priority: 100);

        // Act
        var result = await sequentialBus.PublishAsync(new PriorityEvent { Data = "test" });

        // Assert
        Assert.True(result.Success);
        Assert.Equal(new[] { "InterfaceHigh", "ConcreteLow" }, executionOrder);
    }

    [Fact]
    public async Task PublishAsync_WithSameHandlerNameOnDistinctSubscriptions_ShouldInvokeEachSubscription()
    {
        // Arrange
        var invocations = 0;

        _eventBus.Subscribe<TestEvent>(
            (e, ct) =>
            {
                invocations++;
                return Task.CompletedTask;
            },
            handlerName: "SharedName");

        _eventBus.Subscribe<TestEvent>(
            (e, ct) =>
            {
                invocations++;
                return Task.CompletedTask;
            },
            handlerName: "SharedName");

        // Act
        var result = await _eventBus.PublishAsync(new TestEvent { Data = "test", Value = 1 });

        // Assert
        Assert.Equal(2, invocations);
        Assert.Equal(2, result.HandlersInvoked);
    }

    [Fact]
    public async Task PublishAsync_WithThrowOnNoHandlersAndNoThrowOnHandlerFailure_ShouldThrowNoHandlersRegistered()
    {
        // Arrange
        var bus = CreateSequentialBus(new EventBusOptions
        {
            ThrowOnNoHandlers = true,
            ThrowOnHandlerFailure = false
        });

        // Act & Assert
        await Assert.ThrowsAsync<NoHandlersRegisteredException>(
            () => bus.PublishAsync(new TestEvent { Data = "test", Value = 1 }));
    }

    [Fact]
    public async Task PublishAsync_WhenHandlerTimesOut_RetriesMaxRetryAttemptsTimes()
    {
        // Arrange
        var invocations = 0;
        var deadLetters = new InMemoryDeadLetterRepository();
        var bus = new EventBus(
            options: new EventBusOptions
            {
                DefaultHandlerTimeout = TimeSpan.FromMilliseconds(50),
                MaxRetryAttempts = 2,
                RetryDelay = TimeSpan.FromMilliseconds(1)
            },
            serviceProvider: new ServiceCollection().BuildServiceProvider(),
            deadLetterRepository: deadLetters);

        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                Interlocked.Increment(ref invocations);
                await Task.Delay(Timeout.Infinite, ct);
            },
            handlerName: "SlowHandler");

        // Act
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.Equal(3, invocations);
        Assert.Equal(1, result.FailedHandlers);
        Assert.Equal(1, await deadLetters.CountAsync());
    }

    [Fact]
    public async Task PublishAsync_WhenCallerCancelsDuringHandler_DoesNotDeadLetter()
    {
        // Arrange
        var invocations = 0;
        var handlerStarted = new TaskCompletionSource();
        var deadLetters = new InMemoryDeadLetterRepository();
        // With no retries the cancelled attempt is the final one, the path that previously wrote a dead letter.
        var bus = new EventBus(
            options: new EventBusOptions
            {
                MaxRetryAttempts = 0
            },
            serviceProvider: new ServiceCollection().BuildServiceProvider(),
            deadLetterRepository: deadLetters);

        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                Interlocked.Increment(ref invocations);
                handlerStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            },
            handlerName: "BlockingHandler");

        using var cts = new CancellationTokenSource();

        // Act
        var publish = bus.PublishAsync(new TestEvent(), cancellationToken: cts.Token);
        await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await publish;

        // Assert
        Assert.Equal(1, invocations);
        Assert.Equal(0, await deadLetters.CountAsync());
    }

    [Fact]
    public async Task PublishAsync_WhenCallerCancelsDuringRetryBackOff_DoesNotDeadLetter()
    {
        // Arrange
        var invocations = 0;
        var deadLetters = new InMemoryDeadLetterRepository();
        var bus = new EventBus(
            options: new EventBusOptions
            {
                MaxRetryAttempts = 3,
                RetryDelay = TimeSpan.FromSeconds(10)
            },
            serviceProvider: new ServiceCollection().BuildServiceProvider(),
            deadLetterRepository: deadLetters);

        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                Interlocked.Increment(ref invocations);
                await Task.CompletedTask;
                throw new InvalidOperationException("Transient failure");
            },
            handlerName: "FailingHandler");

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        // Act
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await bus.PublishAsync(new TestEvent(), cancellationToken: cts.Token);
        stopwatch.Stop();

        // Assert
        Assert.Equal(1, invocations);
        Assert.Equal(0, await deadLetters.CountAsync());
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            "Cancellation should interrupt the 10 second back-off.");
    }

    [Fact]
    public async Task PublishAsync_WithSingleConcurrencySlot_OtherHandlerRunsDuringRetryBackOff()
    {
        // Arrange
        var flakyAttempts = 0;
        var log = new ConcurrentQueue<string>();
        var bus = new EventBus(
            options: new EventBusOptions
            {
                MaxConcurrentHandlers = 1,
                AllowParallelHandling = true,
                MaxRetryAttempts = 1,
                RetryDelay = TimeSpan.FromSeconds(2)
            },
            serviceProvider: new ServiceCollection().BuildServiceProvider());

        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                var attempt = Interlocked.Increment(ref flakyAttempts);
                log.Enqueue($"Flaky{attempt}");
                await Task.CompletedTask;
                if (attempt == 1)
                    throw new InvalidOperationException("First attempt fails");
            },
            handlerName: "FlakyHandler",
            priority: 10);

        bus.Subscribe<TestEvent>(
            async (e, ct) =>
            {
                log.Enqueue("Other");
                await Task.CompletedTask;
            },
            handlerName: "OtherHandler",
            priority: 0);

        // Act
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.True(result.Success);
        Assert.Equal(new[] { "Flaky1", "Other", "Flaky2" }, log.ToArray());
    }

    [Fact]
    public async Task PublishAsync_ScopedMiddleware_ResolvesFreshInstancePerPublishAndDisposesIt()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton<ScopedMiddlewareTracker>();
        services.AddScoped<ScopedTrackingMiddleware>();
        services.AddEventBus(options => options.UseMiddleware<ScopedTrackingMiddleware>());
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var bus = provider.GetRequiredService<IEventBus>();
        var tracker = provider.GetRequiredService<ScopedMiddlewareTracker>();
        var handled = 0;

        bus.Subscribe<TestEvent>((e, ct) =>
        {
            Interlocked.Increment(ref handled);
            return Task.CompletedTask;
        }, handlerName: "Counter");

        // Act
        var first = await bus.PublishAsync(new TestEvent());
        var second = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(2, handled);
        Assert.Equal(2, tracker.Instances.Count);
        Assert.NotSame(tracker.Instances[0], tracker.Instances[1]);
        Assert.All(tracker.Instances, instance => Assert.True(instance.Disposed));
        Assert.All(tracker.Providers, p => Assert.NotSame(provider, p));
    }

    [Fact]
    public async Task PublishAsync_NoMiddleware_PublishesSuccessfullyUnderValidatedScopes()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddEventBus();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var bus = provider.GetRequiredService<IEventBus>();
        var handled = 0;

        bus.Subscribe<TestEvent>((e, ct) =>
        {
            Interlocked.Increment(ref handled);
            return Task.CompletedTask;
        }, handlerName: "Counter");

        // Act
        var result = await bus.PublishAsync(new TestEvent());

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, handled);
    }

    private static IEventBus CreateSequentialBus(EventBusOptions options)
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        return new EventBus(options: options, serviceProvider: provider);
    }
}

/// <summary>
/// Records the scoped middleware instances and the service providers they were resolved with.
/// </summary>
public sealed class ScopedMiddlewareTracker
{
    public List<ScopedTrackingMiddleware> Instances { get; } = new();
    public List<IServiceProvider> Providers { get; } = new();
}

/// <summary>
/// Scoped middleware that reports its creation and disposal to <see cref="ScopedMiddlewareTracker"/>.
/// </summary>
public sealed class ScopedTrackingMiddleware : IEventBusMiddleware, IDisposable
{
    private readonly ScopedMiddlewareTracker _tracker;

    public ScopedTrackingMiddleware(ScopedMiddlewareTracker tracker)
    {
        _tracker = tracker;
        lock (tracker)
        {
            tracker.Instances.Add(this);
        }
    }

    public bool Disposed { get; private set; }

    public Task InvokeAsync(EventMiddlewareContext context, EventMiddlewareDelegate next)
    {
        lock (_tracker)
        {
            _tracker.Providers.Add(context.ServiceProvider!);
        }

        return next(context);
    }

    public void Dispose() => Disposed = true;
}

/// <summary>
/// Interface used to verify that handlers registered for an implemented interface participate in priority ordering.
/// </summary>
public interface IPriorityEvent
{
}

/// <summary>
/// Concrete event implementing <see cref="IPriorityEvent"/>.
/// </summary>
public sealed class PriorityEvent : IPriorityEvent
{
    public string Data { get; set; } = string.Empty;
}
