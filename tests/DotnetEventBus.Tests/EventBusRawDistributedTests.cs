#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.Json;
using FluentAssertions;
using Moq;
using Xunit;
using DotnetEventBus.Configuration;
using DotnetEventBus.Formatters;
using DotnetEventBus.Models;
using DotnetEventBus.Repositories;
using DotnetEventBus.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DotnetEventBus.Tests;

/// <summary>
/// Event type that is listed in <see cref="EventBusOptions.KnownEventTypes"/> but never subscribed to.
/// </summary>
public sealed class KnownOnlyRawEvent
{
    public string Name { get; set; } = string.Empty;
}

/// <summary>
/// Tests for <see cref="EventBus.ProcessRawDistributedEventAsync"/> type resolution.
/// </summary>
public sealed class EventBusRawDistributedTests
{
    private static EventBus CreateBus(
        Mock<IDeadLetterRepository> deadLetterRepository,
        IEventFormatter? formatter = null,
        EventBusOptions? options = null)
    {
        deadLetterRepository
            .Setup(r => r.AddAsync(It.IsAny<DeadLetterEntry>(), It.IsAny<CancellationToken>()))
            .Returns<DeadLetterEntry, CancellationToken>((entry, _) => Task.FromResult(entry));

        return new EventBus(
            new InMemoryEventMessageRepository(),
            new InMemorySubscriptionRepository(),
            deadLetterRepository.Object,
            new DeadLetterService(deadLetterRepository.Object),
            formatter ?? new JsonEventFormatter(),
            new ServiceCollection().BuildServiceProvider(),
            options ?? new EventBusOptions { AllowParallelHandling = false });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessRawDistributedEventAsync_SubscribedTypeFromTestAssembly_ResolvesAndDelivers(bool useAssemblyQualifiedName)
    {
        // Arrange
        var deadLetterRepository = new Mock<IDeadLetterRepository>();
        var bus = CreateBus(deadLetterRepository);
        var received = new List<TestEvent>();
        bus.Subscribe<TestEvent>((e, ct) =>
        {
            received.Add(e);
            return Task.CompletedTask;
        }, handlerName: "RawTestHandler");

        var typeName = useAssemblyQualifiedName
            ? typeof(TestEvent).AssemblyQualifiedName!
            : typeof(TestEvent).FullName!;
        var payload = JsonSerializer.Serialize(new TestEvent { Data = "raw", Value = 7 });

        // Act
        var result = await bus.ProcessRawDistributedEventAsync(typeName, payload);

        // Assert
        result.Success.Should().BeTrue();
        received.Should().ContainSingle();
        received[0].Data.Should().Be("raw");
        received[0].Value.Should().Be(7);
        deadLetterRepository.Verify(
            r => r.AddAsync(It.IsAny<DeadLetterEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData("System.IO.FileInfo")]
    [InlineData("System.IO.FileInfo, System.Runtime")]
    public async Task ProcessRawDistributedEventAsync_UnregisteredType_DeadLettersWithoutDeserializing(string typeName)
    {
        // Arrange
        var deadLetterRepository = new Mock<IDeadLetterRepository>();
        var formatter = new Mock<IEventFormatter>();
        var bus = CreateBus(deadLetterRepository, formatter.Object);

        // Act
        var result = await bus.ProcessRawDistributedEventAsync(typeName, "{\"FullName\":\"x\"}");

        // Assert
        result.Success.Should().BeFalse();
        formatter.Verify(f => f.Deserialize(It.IsAny<string>(), It.IsAny<Type>()), Times.Never);
        deadLetterRepository.Verify(
            r => r.AddAsync(
                It.Is<DeadLetterEntry>(e => e.Message.EventType == typeName),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("Does.Not.Exist")]
    [InlineData("Does.Not.Exist, NoSuchAssembly")]
    public async Task ProcessRawDistributedEventAsync_UnknownName_ReturnsFailedResult(string typeName)
    {
        // Arrange
        var bus = CreateBus(new Mock<IDeadLetterRepository>());

        // Act
        var result = await bus.ProcessRawDistributedEventAsync(typeName, "{}");

        // Assert
        result.Success.Should().BeFalse();
        result.MessageId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ProcessRawDistributedEventAsync_TypeListedInKnownEventTypes_ResolvesWithoutSubscription()
    {
        // Arrange
        var deadLetterRepository = new Mock<IDeadLetterRepository>();
        var options = new EventBusOptions { AllowParallelHandling = false, DeadLetterOnNoHandlers = true };
        options.KnownEventTypes.Add(typeof(KnownOnlyRawEvent));
        var bus = CreateBus(deadLetterRepository, options: options);

        var payload = JsonSerializer.Serialize(new KnownOnlyRawEvent { Name = "allowed" });

        // Act
        await bus.ProcessRawDistributedEventAsync(typeof(KnownOnlyRawEvent).FullName!, payload);

        // Assert: the event reached publishing, so the no-handlers dead letter is recorded
        // rather than the unknown-type entry.
        deadLetterRepository.Verify(
            r => r.AddAsync(
                It.Is<DeadLetterEntry>(e => e.FailedHandlerName == "NoHandlersRegistered"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
