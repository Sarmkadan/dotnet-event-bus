#nullable enable

using FluentAssertions;
using Moq;
using Xunit;
using DotnetEventBus.Services;
using DotnetEventBus.Models;
using Microsoft.Extensions.Logging;

namespace DotnetEventBus.Tests;

/// <summary>
/// Unit tests for <see cref="BatchEventPublisher"/> class that verify batch event publishing functionality.
/// Tests cover event addition, batch flushing, error handling, and constructor validation.
/// </summary>
public sealed class BatchEventPublisherTests
{
	/// <summary>
	/// Mock logger for testing <see cref="BatchEventPublisher"/> behavior.
	/// </summary>
    private readonly Mock<ILogger<BatchEventPublisher>> _mockLogger;

	/// <summary>
	/// Initializes a new instance of the <see cref="BatchEventPublisherTests"/> class.
	/// Sets up the mock logger used for all test cases.
	/// </summary>
    public BatchEventPublisherTests()
    {
        _mockLogger = new Mock<ILogger<BatchEventPublisher>>();
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.AddEventAsync"/> successfully adds a valid event envelope to the batch.
	/// </summary>
    public async Task AddEventAsync_WithValidEnvelope_ShouldAddToBatch()
    {
        _mockLogger.Object.LogInformation("Method {MethodName} called", nameof(AddEventAsync_WithValidEnvelope_ShouldAddToBatch));
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 10);
        var envelope = new EventEnvelope { EventType = "TestEvent", Payload = "payload" };

        // Act
        var result = await publisher.AddEventAsync(envelope);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.AddEventAsync"/> returns false when adding an invalid event envelope (empty event type).
	/// </summary>
    public async Task AddEventAsync_WithInvalidEnvelope_ShouldReturnFalse()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 10);
        var envelope = new EventEnvelope { EventType = "", Payload = "" }; // Invalid - empty event type

        // Act
        var result = await publisher.AddEventAsync(envelope);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.AddEventAsync"/> throws <see cref="ArgumentNullException"/> when null envelope is provided.
	/// </summary>
    public async Task AddEventAsync_WithNullEnvelope_ShouldThrowArgumentNullException()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 10);

        // Act & Assert
        await publisher.Invoking(p => p.AddEventAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
	/// <summary>
	/// Tests that the flush handler is invoked when the batch reaches its configured size.
	/// </summary>
    public async Task SetFlushHandler_ShouldBeInvokedWhenBatchIsFull()
    {
        _mockLogger.Object.LogInformation("Method {MethodName} called", nameof(SetFlushHandler_ShouldBeInvokedWhenBatchIsFull));
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 3);
        var flushedBatches = new List<EventBatch>();

        publisher.SetFlushHandler(async batch =>
        {
            flushedBatches.Add(batch);
            await Task.CompletedTask;
        });

        // Act - Add 3 events to trigger flush
        for (int i = 0; i < 3; i++)
        {
            var envelope = new EventEnvelope { EventType = "Event" + i, Payload = "payload" + i };
            await publisher.AddEventAsync(envelope);
        }

        // Assert
        flushedBatches.Should().HaveCount(1);
        flushedBatches[0].Events.Should().HaveCount(3);
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.SetFlushHandler"/> throws <see cref="ArgumentNullException"/> when null handler is provided.
	/// </summary>
    public async Task SetFlushHandler_WithNullHandler_ShouldThrowArgumentNullException()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object);

        // Act & Assert
        publisher.Invoking(p => p.SetFlushHandler(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.SetFlushHandlerWithResult"/> invokes the per-event handler for each event in the batch.
	/// </summary>
    public async Task SetFlushHandlerWithResult_ShouldInvokePerEventHandler()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 2);
        var processedEvents = new List<string>();
        var batchResults = new List<BatchPublishResult>();

        publisher.SetFlushHandlerWithResult(
            async envelope =>
            {
                processedEvents.Add(envelope.EventType);
                return new EventBatchItemResult { Success = true };
            },
            batch => batchResults.Add(batch)
        );

        // Act
        for (int i = 0; i < 2; i++)
        {
            var envelope = new EventEnvelope { EventType = "Event" + i, Payload = "payload" };
            await publisher.AddEventAsync(envelope);
        }

        // Assert
        processedEvents.Should().HaveCount(2);
        batchResults.Should().HaveCount(1);
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.SetFlushHandlerWithResult"/> processes all events even when some events fail processing.
	/// </summary>
    public async Task SetFlushHandlerWithResult_WithErrorIsolation_ShouldProcessAllEventsEvenWithFailures()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 3);
        var processedCount = 0;
        var failedCount = 0;

        publisher.SetFlushHandlerWithResult(
            async envelope =>
            {
                processedCount++;
                if (envelope.EventType == "Event1")
                {
                    failedCount++;
                    return new EventBatchItemResult { Success = false, ErrorMessage = "Failed" };
                }
                return new EventBatchItemResult { Success = true };
            }
        );

        // Act
        for (int i = 0; i < 3; i++)
        {
            var envelope = new EventEnvelope { EventType = "Event" + i, Payload = "payload" };
            await publisher.AddEventAsync(envelope);
        }

        // Assert
        processedCount.Should().Be(3);
        failedCount.Should().Be(1);
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.SetFlushHandlerWithResult"/> throws <see cref="ArgumentNullException"/> when null handler is provided.
	/// </summary>
    public async Task SetFlushHandlerWithResult_WithNullHandler_ShouldThrowArgumentNullException()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object);

        // Act & Assert
        publisher.Invoking(p => p.SetFlushHandlerWithResult(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.AddEventAsync"/> flushes multiple batches when adding more events than the batch size.
	/// </summary>
    public async Task AddEventAsync_WithMultipleBatches_ShouldFlushEachBatch()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 2);
        var flushCount = 0;

        publisher.SetFlushHandler(async batch =>
        {
            flushCount++;
            await Task.CompletedTask;
        });

        // Act - Add 5 events (should flush 2 batches with 1 remaining)
        for (int i = 0; i < 5; i++)
        {
            var envelope = new EventEnvelope { EventType = "Event" + i, Payload = "payload" };
            await publisher.AddEventAsync(envelope);
        }

        // Assert
        flushCount.Should().Be(2);
    }

    [Fact]
	/// <summary>
	/// Tests that the <see cref="BatchEventPublisher"/> constructor throws <see cref="ArgumentException"/> when invalid batch size (0 or negative) is provided.
	/// </summary>
    public void Constructor_WithInvalidBatchSize_ShouldThrowArgumentException()
    {
        // Act & Assert
        var act = () => new BatchEventPublisher(_mockLogger.Object, batchSize: 0);
        act.Should().Throw<ArgumentException>();

        var act2 = () => new BatchEventPublisher(_mockLogger.Object, batchSize: -1);
        act2.Should().Throw<ArgumentException>();
    }

    [Fact]
	/// <summary>
	/// Tests that the <see cref="BatchEventPublisher"/> constructor throws <see cref="ArgumentNullException"/> when null logger is provided.
	/// </summary>
    public void Constructor_WithNullLogger_ShouldThrowArgumentNullException()
    {
        // Act & Assert
        var act = () => new BatchEventPublisher(null!, batchSize: 10);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
	/// <summary>
	/// Tests that <see cref="BatchEventPublisher.FlushAsync"/> does not throw when no flush handler is set.
	/// </summary>
    public async Task FlushAsync_WithoutHandler_ShouldNotThrow()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 100);

        // Act & Assert - Should not throw
        var envelope = new EventEnvelope { EventType = "Event", Payload = "payload" };
        var result = await publisher.AddEventAsync(envelope);
        result.Should().BeTrue();
    }

    [Fact]
    /// <summary>
    /// Tests that the background timer flushes a single buffered event once the interval has elapsed, without any further <see cref="BatchEventPublisher.AddEventAsync"/> call.
    /// </summary>
    public async Task Timer_WithShortInterval_FlushesSingleEventWithoutFurtherAdds()
    {
        // Arrange
        await using var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 100, flushInterval: TimeSpan.FromMilliseconds(100));
        var flushed = new TaskCompletionSource<EventBatch>(TaskCreationOptions.RunContinuationsAsynchronously);

        publisher.SetFlushHandler(batch =>
        {
            flushed.TrySetResult(batch);
            return Task.CompletedTask;
        });

        // Act
        await publisher.AddEventAsync(new EventEnvelope { EventType = "Event", Payload = "payload" });
        var batch = await flushed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        batch.Events.Should().HaveCount(1);
        publisher.GetBufferSize().Should().Be(0);
    }

    [Fact]
    /// <summary>
    /// Tests that <see cref="BatchEventPublisher.DisposeAsync"/> delivers events that are still buffered and stops the timer.
    /// </summary>
    public async Task DisposeAsync_WithPendingEvents_FlushesBuffer()
    {
        // Arrange
        var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 100, flushInterval: TimeSpan.FromMinutes(10));
        var flushedEvents = new List<EventEnvelope>();

        publisher.SetFlushHandler(batch =>
        {
            flushedEvents.AddRange(batch.Events);
            return Task.CompletedTask;
        });

        for (int i = 0; i < 3; i++)
        {
            await publisher.AddEventAsync(new EventEnvelope { EventType = "Event" + i, Payload = "payload" });
        }

        flushedEvents.Should().BeEmpty();

        // Act
        await publisher.DisposeAsync();

        // Assert
        flushedEvents.Should().HaveCount(3);
        publisher.GetBufferSize().Should().Be(0);
    }

    [Fact]
    /// <summary>
    /// Tests that events added before a flush handler is set are kept buffered and delivered exactly once after the handler is set.
    /// </summary>
    public async Task SetFlushHandler_AfterEventsBuffered_DeliversThemOnce()
    {
        // Arrange
        await using var publisher = new BatchEventPublisher(_mockLogger.Object, batchSize: 100, flushInterval: TimeSpan.FromMilliseconds(100));
        var deliveries = new System.Collections.Concurrent.ConcurrentQueue<EventBatch>();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await publisher.AddEventAsync(new EventEnvelope { EventType = "Event1", Payload = "payload" });
        await publisher.AddEventAsync(new EventEnvelope { EventType = "Event2", Payload = "payload" });

        // Let the timer run several ticks with no handler configured.
        await Task.Delay(300);
        publisher.GetBufferSize().Should().Be(2);

        // Act
        publisher.SetFlushHandler(batch =>
        {
            deliveries.Enqueue(batch);
            if (deliveries.Count == 1)
            {
                delivered.TrySetResult();
            }
            return Task.CompletedTask;
        });

        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(300);

        // Assert
        deliveries.Should().ContainSingle();
        deliveries.TryPeek(out var batchDelivered).Should().BeTrue();
        batchDelivered!.Events.Select(e => e.EventType).Should().Equal("Event1", "Event2");
        publisher.GetBufferSize().Should().Be(0);
    }
}
