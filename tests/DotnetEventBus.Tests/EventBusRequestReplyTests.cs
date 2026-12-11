#nullable enable

using DotnetEventBus.Configuration;
using DotnetEventBus.Exceptions;
using DotnetEventBus.Handlers;
using DotnetEventBus.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DotnetEventBus.Tests;

/// <summary>
/// Unit tests for in-process request/reply on <see cref="EventBus"/>: <c>SubscribeRequest</c> and <c>SendAsync</c>.
/// </summary>
public sealed class EventBusRequestReplyTests
{
    private readonly EventBus _bus = new(
        options: new EventBusOptions(),
        serviceProvider: new ServiceCollection().BuildServiceProvider());

    [Fact]
    public async Task SendAsync_WithRegisteredHandler_ReturnsHandlerResponse()
    {
        _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler((request, _) => Task.FromResult(new ReplyResponse { Text = "re: " + request.Text })));

        var response = await _bus.SendAsync<ReplyRequest, ReplyResponse>(new ReplyRequest { Text = "hello" });

        response.Text.Should().Be("re: hello");
    }

    [Fact]
    public async Task SendAsync_WhenHandlerExceedsTimeout_ThrowsTimeoutException()
    {
        _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new ReplyResponse();
            }));

        var act = () => _bus.SendAsync<ReplyRequest, ReplyResponse>(
            new ReplyRequest(),
            timeout: TimeSpan.FromMilliseconds(50));

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task SendAsync_WhenCallerCancels_ThrowsOperationCanceledException()
    {
        _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new ReplyResponse();
            }));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var act = () => _bus.SendAsync<ReplyRequest, ReplyResponse>(
            new ReplyRequest(),
            timeout: TimeSpan.FromSeconds(10),
            cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SendAsync_WithoutHandler_ThrowsNoHandlersRegisteredException()
    {
        var act = () => _bus.SendAsync<ReplyRequest, ReplyResponse>(new ReplyRequest());

        await act.Should().ThrowAsync<NoHandlersRegisteredException>();
    }

    [Fact]
    public void SubscribeRequest_WhenHandlerAlreadyRegisteredForType_ThrowsInvalidOperationException()
    {
        _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler((_, _) => Task.FromResult(new ReplyResponse())));

        var act = () => _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler((_, _) => Task.FromResult(new ReplyResponse())));

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Dispose_OfRequestRegistration_UnregistersHandler()
    {
        var registration = _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler((_, _) => Task.FromResult(new ReplyResponse())));

        registration.Dispose();

        var act = () => _bus.SendAsync<ReplyRequest, ReplyResponse>(new ReplyRequest());
        await act.Should().ThrowAsync<NoHandlersRegisteredException>();
    }

    [Fact]
    public async Task Dispose_OfEarlierRegistration_DoesNotRemoveLaterHandler()
    {
        var first = _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler((_, _) => Task.FromResult(new ReplyResponse { Text = "first" })));
        first.Dispose();

        _bus.SubscribeRequest<ReplyRequest, ReplyResponse>(
            new DelegateReplyHandler((_, _) => Task.FromResult(new ReplyResponse { Text = "second" })));

        first.Dispose();

        var response = await _bus.SendAsync<ReplyRequest, ReplyResponse>(new ReplyRequest());
        response.Text.Should().Be("second");
    }

    private sealed class ReplyRequest
    {
        public string Text { get; set; } = string.Empty;
    }

    private sealed class ReplyResponse
    {
        public string Text { get; set; } = string.Empty;
    }

    private sealed class DelegateReplyHandler : RequestHandlerBase<ReplyRequest, ReplyResponse>
    {
        private readonly Func<ReplyRequest, CancellationToken, Task<ReplyResponse>> _handle;

        public DelegateReplyHandler(Func<ReplyRequest, CancellationToken, Task<ReplyResponse>> handle)
        {
            _handle = handle;
        }

        public override Task<ReplyResponse> Handle(ReplyRequest request, CancellationToken cancellationToken = default)
            => _handle(request, cancellationToken);
    }
}
