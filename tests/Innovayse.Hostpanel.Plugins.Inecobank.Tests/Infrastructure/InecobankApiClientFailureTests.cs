using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Http;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Exceptions;
using Innovayse.Hostpanel.Plugins.Inecobank.Tests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Infrastructure;

/// <summary>
/// <see cref="InecobankApiClient"/> must only ever throw <see cref="InecobankApiException"/>: the
/// failures of the resilience pipeline in front of it are translated, and a cancellation the
/// caller asked for stays a cancellation.
/// </summary>
public class InecobankApiClientFailureTests : IAsyncLifetime
{
    /// <summary>The loopback server standing in for the gateway; the client's requests are redirected to it.</summary>
    private StubHttpServer _http = null!;

    /// <summary>Starts the stub gateway before each test.</summary>
    /// <returns>A task that completes when the server listens.</returns>
    public async Task InitializeAsync()
    {
        _http = await StubHttpServer.StartAsync();
    }

    /// <summary>Stops the stub gateway after each test.</summary>
    /// <returns>A task that completes when the server is down.</returns>
    public async Task DisposeAsync()
    {
        await _http.DisposeAsync();
    }

    /// <summary>Builds the HTTP client every request of which reaches the stub gateway.</summary>
    /// <returns>The client.</returns>
    private HttpClient CreateHttpClient() => new(new RedirectToStubHandler(_http.BaseAddress));

    /// <summary>Client options pointing at a non-existent test endpoint.</summary>
    private static readonly InecobankClientOptions Options =
        new("https://testpg.example.am", "merchant-api", "secret-pw");

    /// <summary>A timeout rejected by the resilience pipeline surfaces as a transport failure of the client's own type.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WrapsAPipelineTimeoutAsync()
    {
        var timeout = new TimeoutRejectedException("timed out");
        var client = CreateClient(timeout);

        var thrown = await Assert.ThrowsAsync<InecobankApiException>(() =>
            client.RefundAsync("gw-order-1", 500, CancellationToken.None));

        thrown.Kind.Should().NotBe(InecobankFailureKind.Gateway);
        thrown.InnerException.Should().BeSameAs(timeout);
    }

    /// <summary>An open circuit surfaces as a transport failure of the client's own type.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_WrapsAnOpenCircuitAsync()
    {
        var open = new BrokenCircuitException("circuit open");
        var client = CreateClient(open);

        var thrown = await Assert.ThrowsAsync<InecobankApiException>(() =>
            client.GetOrderStatusAsync("gw-order-1", null, CancellationToken.None));

        thrown.Kind.Should().NotBe(InecobankFailureKind.Gateway);
        thrown.InnerException.Should().BeSameAs(open);
    }

    /// <summary>The HTTP client's own timeout, which cancels the call without the caller asking, is a transport failure.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RegisterOrderAsync_WrapsAnHttpClientTimeoutAsync()
    {
        var client = CreateClient(new TaskCanceledException("The request was canceled due to the configured timeout."));

        var thrown = await Assert.ThrowsAsync<InecobankApiException>(() => client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r", "Invoice #1", "hy", 1800),
            CancellationToken.None));

        thrown.Kind.Should().NotBe(InecobankFailureKind.Gateway);
    }

    /// <summary>
    /// A dropped connection is a transport failure whose cause is the helper's fault, and the original message, which
    /// can carry the address, is not repeated.
    /// </summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WrapsADroppedConnectionWithoutItsMessageAsync()
    {
        var client = CreateClient(new HttpRequestException("connection reset by testpg.example.am"));

        var thrown = await Assert.ThrowsAsync<InecobankApiException>(() =>
            client.RefundAsync("gw-order-1", 500, CancellationToken.None));

        thrown.Kind.Should().NotBe(InecobankFailureKind.Gateway);
        thrown.Message.Should().NotContain("testpg");
        thrown.InnerException.Should().BeOfType<PluginHttpException>()
            .Which.Fault.Should().Be(PluginHttpFault.Transport);
    }

    /// <summary>A response larger than the limit is refused as a transport failure, without reading it.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_RefusesAnOversizedResponseAsync()
    {
        _http.Enqueue(new string('x', (1024 * 1024) + 1));
        var client = new InecobankApiClient(
            CreateHttpClient(), new PluginHttp(TimeProvider.System), Options, NullLogger.Instance);

        var thrown = await Assert.ThrowsAsync<InecobankApiException>(() =>
            client.GetOrderStatusAsync("gw-order-1", null, CancellationToken.None));

        thrown.Kind.Should().NotBe(InecobankFailureKind.Gateway);
        thrown.InnerException.Should().BeOfType<PluginHttpException>()
            .Which.Fault.Should().Be(PluginHttpFault.TooLarge);
    }

    /// <summary>
    /// The client the host gives a plugin returns a redirect answer as it is: the contract the plugin relies on to
    /// decide for itself whether an address a response names is acceptable.
    /// </summary>
    /// <returns>A task that completes when the contract check passed.</returns>
    [Fact]
    public Task HostClient_DoesNotFollowARedirectAsync()
    {
        return PluginHttpContract.AssertRedirectIsNotFollowedAsync(
            () => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }));
    }

    /// <summary>A cancellation the caller requested is not turned into a gateway failure.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_LetsCallerCancellationPropagateAsync()
    {
        var client = CreateClient(new TaskCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.RefundAsync("gw-order-1", 500, cancelled.Token));
    }

    /// <summary>A JSON answer that is not an object is wrapped in the plugin's own exception, not left to throw from a property read.</summary>
    /// <param name="body">The stand-in gateway's answer.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    [InlineData("42")]
    public async Task GetOrderStatusAsync_WrapsAJsonAnswerThatIsNotAnObjectAsync(string body)
    {
        _http.Enqueue(body);
        var client = new InecobankApiClient(
            CreateHttpClient(), new PluginHttp(TimeProvider.System), Options, NullLogger.Instance);

        var act = () => client.GetOrderStatusAsync("gw-order-1", null, CancellationToken.None);

        (await act.Should().ThrowAsync<InecobankApiException>()).Which.Message.Should().Contain("not a JSON object");
    }

    /// <summary>A numeric string is read the same whatever the machine culture is.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_ReadsNumericStringsWithTheInvariantCultureAsync()
    {
        _http.Enqueue("""{"errorCode":"0","orderStatus":"2","amount":"120000","currency":"051"}""");
        var client = new InecobankApiClient(
            CreateHttpClient(), new PluginHttp(TimeProvider.System), Options, NullLogger.Instance);
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");

            var status = await client.GetOrderStatusAsync("gw-order-1", null, CancellationToken.None);

            status.OrderStatus.Should().Be(2);
            status.Amount.Should().Be(120000);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>A status number too large for an integer reads as absent instead of throwing a non-gateway exception.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_ReadsAnOutOfRangeNumberAsAbsentAsync()
    {
        _http.Enqueue("""{"errorCode":0,"orderStatus":99999999999}""");
        var client = new InecobankApiClient(
            CreateHttpClient(), new PluginHttp(TimeProvider.System), Options, NullLogger.Instance);

        var status = await client.GetOrderStatusAsync("gw-order-1", null, CancellationToken.None);

        status.OrderStatus.Should().BeNull();
        status.ErrorCode.Should().Be(0);
    }

    /// <summary>Builds a client whose every request fails with the given exception.</summary>
    /// <param name="failure">The exception the transport throws.</param>
    /// <returns>The client under test.</returns>
    private static InecobankApiClient CreateClient(Exception failure) =>
        new(
            new HttpClient(new ThrowingHttpMessageHandler(failure)),
            new PluginHttp(TimeProvider.System),
            Options,
            NullLogger.Instance);
}
