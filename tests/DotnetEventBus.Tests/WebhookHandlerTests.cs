using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DotnetEventBus.Integration;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace DotnetEventBus.Tests;

public class WebhookHandlerTests
{
    [Fact]
    public void Subscribe_ShouldAddSubscriptionAndAssignId_WhenIdIsNull()
    {
        // Arrange
        var loggerMock = new Mock<ILogger<WebhookHandler>>();
        var handler = new WebhookHandler(logger: loggerMock.Object);
        var subscription = new WebhookSubscription
        {
            Url = "https://example.com/webhook",
            EventTypes = new List<string> { "test.event" }
            // Id left null on purpose
        };

        // Act
        handler.Subscribe(subscription);

        // Assert
        subscription.Id.Should().NotBeNullOrEmpty();
        var all = handler.GetAllSubscriptions();
        all.Should().ContainSingle()
            .Which.Should().BeSameAs(subscription);
    }

    [Fact]
    public void Subscribe_ShouldThrowArgumentNullException_WhenSubscriptionIsNull()
    {
        // Arrange
        var handler = new WebhookHandler();

        // Act
        Action act = () => handler.Subscribe(null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Unsubscribe_ShouldRemoveExistingSubscription_AndReturnTrue()
    {
        // Arrange
        var handler = new WebhookHandler();
        var subscription = new WebhookSubscription
        {
            Url = "https://example.com",
            EventTypes = new List<string> { "event" }
        };
        handler.Subscribe(subscription);
        var id = subscription.Id!;

        // Act
        var result = handler.Unsubscribe(id);

        // Assert
        result.Should().BeTrue();
        handler.GetAllSubscriptions().Should().BeEmpty();
    }

    [Fact]
    public void Unsubscribe_ShouldReturnFalse_WhenIdNotFound()
    {
        // Arrange
        var handler = new WebhookHandler();

        // Act
        var result = handler.Unsubscribe("non-existent-id");

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void GetWebhooksForEvent_ShouldReturnOnlyActiveMatchingSubscriptions()
    {
        // Arrange
        var handler = new WebhookHandler();
        var matchingActive = new WebhookSubscription
        {
            Url = "https://active.com",
            EventTypes = new List<string> { "order.created" },
            IsActive = true
        };
        var matchingInactive = new WebhookSubscription
        {
            Url = "https://inactive.com",
            EventTypes = new List<string> { "order.created" },
            IsActive = false
        };
        var wildcard = new WebhookSubscription
        {
            Url = "https://wildcard.com",
            EventTypes = new List<string> { "*" },
            IsActive = true
        };
        var nonMatching = new WebhookSubscription
        {
            Url = "https://other.com",
            EventTypes = new List<string> { "customer.updated" },
            IsActive = true
        };

        handler.Subscribe(matchingActive);
        handler.Subscribe(matchingInactive);
        handler.Subscribe(wildcard);
        handler.Subscribe(nonMatching);

        // Act
        var result = handler.GetWebhooksForEvent("order.created").ToList();

        // Assert
        result.Should().Contain(matchingActive);
        result.Should().Contain(wildcard);
        result.Should().NotContain(matchingInactive);
        result.Should().NotContain(nonMatching);
    }

    [Fact]
    public void GenerateSignature_ShouldReturnEmpty_WhenSigningSecretIsNull()
    {
        // Arrange
        var handler = new WebhookHandler(); // no secret

        // Act
        var signature = handler.GenerateSignature("payload");

        // Assert
        signature.Should().BeEmpty();
    }

    [Fact]
    public void GenerateSignature_ShouldReturnCorrectBase64Signature_WhenSecretProvided()
    {
        // Arrange
        const string secret = "super-secret";
        const string payload = "test-payload";
        var handler = new WebhookHandler(secret);

        // Compute expected signature using the same algorithm
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var expectedHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        var expectedSignature = Convert.ToBase64String(expectedHash);

        // Act
        var actualSignature = handler.GenerateSignature(payload);

        // Assert
        actualSignature.Should().Be(expectedSignature);
    }

    [Fact]
    public void VerifySignature_ShouldReturnTrue_WhenSignatureMatches()
    {
        // Arrange
        const string secret = "my-secret";
        const string payload = "payload-data";
        var handler = new WebhookHandler(secret);
        var validSignature = handler.GenerateSignature(payload);

        // Act
        var result = handler.VerifySignature(payload, validSignature);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void VerifySignature_ShouldReturnFalse_WhenSignatureDoesNotMatch()
    {
        // Arrange
        const string secret = "my-secret";
        const string payload = "payload-data";
        var handler = new WebhookHandler(secret);
        var invalidSignature = "invalid-signature";

        // Act
        var result = handler.VerifySignature(payload, invalidSignature);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void VerifySignature_ShouldReturnTrue_WhenSignatureComputedIndependently()
    {
        // Arrange
        const string secret = "my-secret";
        const string payload = "payload-data";
        var handler = new WebhookHandler(secret);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));

        // Act
        var result = handler.VerifySignature(payload, signature);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void VerifySignature_ShouldReturnFalse_WhenOneCharacterIsChanged()
    {
        // Arrange
        const string secret = "my-secret";
        const string payload = "payload-data";
        var handler = new WebhookHandler(secret);
        var signature = handler.GenerateSignature(payload);
        var tampered = (signature[0] == 'A' ? 'B' : 'A') + signature[1..];

        // Act
        var result = handler.VerifySignature(payload, tampered);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void VerifySignature_ShouldReturnFalseWithoutThrowing_WhenSignatureIsNotBase64()
    {
        // Arrange
        var handler = new WebhookHandler("my-secret");

        // Act
        var result = handler.VerifySignature("payload-data", "not*base64!");

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void VerifySignature_ShouldReturnFalse_WhenSignatureIsNullAndSecretIsSet()
    {
        // Arrange
        var handler = new WebhookHandler("my-secret");

        // Act
        var result = handler.VerifySignature("payload-data", null!);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void UpdateSubscription_ShouldApplyUpdatesAndReturnTrue()
    {
        // Arrange
        var loggerMock = new Mock<ILogger<WebhookHandler>>();
        var handler = new WebhookHandler(logger: loggerMock.Object);
        var subscription = new WebhookSubscription
        {
            Url = "https://old.com",
            EventTypes = new List<string> { "event" }
        };
        handler.Subscribe(subscription);
        var id = subscription.Id!;

        // Act
        var result = handler.UpdateSubscription(id, s => s.Url = "https://new.com");

        // Assert
        result.Should().BeTrue();
        var updated = handler.GetAllSubscriptions().First();
        updated.Url.Should().Be("https://new.com");
    }

    [Fact]
    public void UpdateSubscription_ShouldReturnFalse_WhenSubscriptionNotFound()
    {
        // Arrange
        var handler = new WebhookHandler();

        // Act
        var result = handler.UpdateSubscription("non-existent-id", s => s.Url = "https://new.com");

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task DeliverEventAsync_ShouldMakeSingleCallAndThrow_WhenClientReturns400()
    {
        // Arrange
        var subscription = CreateSubscription();
        var stub = ScriptedHandler.Respond(HttpStatusCode.BadRequest);
        var handler = new WebhookHandler(stub);

        // Act
        var act = () => handler.DeliverEventAsync(subscription, new { OrderId = 42 }, "order.created");

        // Assert
        await act.Should().ThrowAsync<HandlerInvocationException>();
        stub.CallCount.Should().Be(1);
        subscription.LastDeliveryStatusCode.Should().Be(400);
        subscription.LastError.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task DeliverEventAsync_ShouldRetryTwiceAndSucceed_WhenTwoServiceUnavailableThenOk()
    {
        // Arrange
        var subscription = CreateSubscription();
        var stub = ScriptedHandler.Respond(
            HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.OK);
        var handler = new WebhookHandler(stub);

        // Act
        var result = await handler.DeliverEventAsync(subscription, new { OrderId = 42 }, "order.created");

        // Assert
        result.Success.Should().BeTrue();
        stub.CallCount.Should().Be(3);
        subscription.LastDeliveryStatus.Should().Be("Success");
        subscription.LastDeliveryStatusCode.Should().Be(200);
        subscription.LastError.Should().BeNull();
    }

    [Fact]
    public async Task DeliverEventAsync_ShouldMakeMaxRetryAttemptsPlusOneCallsAndSetLastError_WhenServerKeepsFailing()
    {
        // Arrange
        var subscription = CreateSubscription(maxRetryAttempts: 3);
        var stub = ScriptedHandler.Respond(HttpStatusCode.InternalServerError);
        var handler = new WebhookHandler(stub);

        // Act
        var act = () => handler.DeliverEventAsync(subscription, new { OrderId = 42 }, "order.created");

        // Assert
        await act.Should().ThrowAsync<HandlerInvocationException>()
            .Where(e => e.RetryAttempts == 3);
        stub.CallCount.Should().Be(4); // initial attempt + 3 retries
        subscription.LastDeliveryStatusCode.Should().Be(500);
        subscription.LastError.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task DeliverEventAsync_ShouldSendSubscriptionHeadersAndEventType()
    {
        // Arrange
        var subscription = CreateSubscription();
        subscription.Headers["X-Api-Key"] = "test-api-key";
        var stub = ScriptedHandler.Respond(HttpStatusCode.OK);
        var handler = new WebhookHandler(stub);

        // Act
        await handler.DeliverEventAsync(subscription, new { OrderId = 42 }, "order.created");

        // Assert
        var request = stub.Requests.Should().ContainSingle().Subject;
        request.Headers.GetValues("X-Api-Key").Should().ContainSingle().Which.Should().Be("test-api-key");
        request.Headers.GetValues("X-Event-Type").Should().ContainSingle().Which.Should().Be("order.created");
    }

    private static WebhookSubscription CreateSubscription(int maxRetryAttempts = 3) => new()
    {
        Url = "https://example.com/webhook",
        EventTypes = new List<string> { "order.created" },
        MaxRetryAttempts = maxRetryAttempts,
        InitialRetryDelay = TimeSpan.FromMilliseconds(1),
        UseJitter = false
    };

    /// <summary>
    /// Records every outgoing request and answers with the scripted status codes in order; the last one repeats.
    /// </summary>
    private sealed class ScriptedHandler(IReadOnlyList<HttpStatusCode> statuses) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        public int CallCount => Requests.Count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var status = statuses[Math.Min(Requests.Count - 1, statuses.Count - 1)];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("response body") });
        }

        public static ScriptedHandler Respond(params HttpStatusCode[] statuses) => new(statuses);
    }
}
