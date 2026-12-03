using System.Net;
using System.Text.Json;
using Hostpanel.Sdk.Plugins.Http;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Exceptions;
using Innovayse.Hostpanel.Plugins.Inecobank.Tests.Fixtures;
using Microsoft.Extensions.Logging.Abstractions;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Infrastructure;

/// <summary>Tests for <see cref="InecobankApiClient"/> request encoding and response parsing.</summary>
public class InecobankApiClientTests : IAsyncLifetime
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

    /// <summary>Builds a client wired to the stub gateway.</summary>
    /// <returns>The client under test; the stub gateway's responses and requests are controlled through the test's server.</returns>
    private InecobankApiClient CreateClient()
    {
        return new InecobankApiClient(
            CreateHttpClient(), new PluginHttp(TimeProvider.System), Options, NullLogger.Instance);
    }

    /// <summary>Register order async, sends credentials amount and explicit currency.</summary>
    [Fact]
    public async Task RegisterOrderAsync_SendsCredentialsAmountAndExplicitCurrency()
    {
        var client = CreateClient();
        _http.Enqueue("""{"orderId":"32faa424-858a","formUrl":"https://testpg.example.am/pay?mdOrder=32faa424-858a"}""");

        var result = await client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV42-1755850000", 250000, "051",
                "https://portal.example.com/payment/result?invoice=42", "Invoice #42", "hy", 1800),
            CancellationToken.None);

        result.OrderId.Should().Be("32faa424-858a");
        result.FormUrl.Should().Be("https://testpg.example.am/pay?mdOrder=32faa424-858a");
        _http.Requests.Should().ContainSingle();
        _http.Requests[0].PathAndQuery.Should().Be("/payment/rest/register.do");
        var body = _http.Requests[0].Body;
        body.Should().Contain("userName=merchant-api");
        body.Should().Contain("password=secret-pw");
        body.Should().Contain("orderNumber=INV42-1755850000");
        body.Should().Contain("amount=250000");
        body.Should().Contain("currency=051"); // gateway defaults to 643 (RUB) when omitted, so it must always be explicit
        body.Should().Contain("language=hy");
        // The payer who fails or abandons the page comes back to the same address, and the order expires after 30 minutes.
        body.Should().Contain("failUrl=https%3A%2F%2Fportal.example.com%2Fpayment%2Fresult%3Finvoice%3D42");
        body.Should().Contain("sessionTimeoutSecs=1800");
    }

    /// <summary>Register order async, sanitizes forbidden description characters.</summary>
    [Fact]
    public async Task RegisterOrderAsync_SanitizesForbiddenDescriptionCharacters()
    {
        var client = CreateClient();
        _http.Enqueue("""{"orderId":"o1","formUrl":"https://testpg.example.am/pay"}""");

        await client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r",
                "50% off + extras\r\nline2" + new string('x', 120), null, 1800),
            CancellationToken.None);

        var body = System.Net.WebUtility.UrlDecode(_http.Requests[0].Body);
        var description = body.Split('&').First(p => p.StartsWith("description="))["description=".Length..];
        description.Should().NotContainAny("%", "+", "\r", "\n");
        description.Length.Should().BeLessThanOrEqualTo(99);
    }

    /// <summary>Register order async, non zero error code, throws with code.</summary>
    [Fact]
    public async Task RegisterOrderAsync_NonZeroErrorCode_ThrowsWithCode()
    {
        var client = CreateClient();
        _http.Enqueue("""{"errorCode":"1","errorMessage":"Order already processed"}""");

        var act = () => client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r", null, null, 1800),
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InecobankApiException>();
        ex.Which.GatewayCode.Should().Be(1);
    }

    /// <summary>Get order status async, parses string and number error codes.</summary>
    /// <param name="json">The gateway response body.</param>
    /// <param name="expectedError">Error code that should be parsed.</param>
    /// <param name="expectedStatus">Order status that should be parsed, or null.</param>
    /// <param name="expectedRef">Authorization reference that should be parsed, or null.</param>
    [Theory]
    [InlineData("""{"errorCode":0,"orderStatus":2,"authRefNum":"ref-777"}""", 0, 2, "ref-777")]
    [InlineData("""{"errorCode":"0","orderStatus":0}""", 0, 0, null)]
    [InlineData("""{"errorCode":6,"errorMessage":"Незарегистрированный OrderId"}""", 6, null, null)]
    public async Task GetOrderStatusAsync_ParsesStringAndNumberErrorCodes(
        string json, int expectedError, int? expectedStatus, string? expectedRef)
    {
        var client = CreateClient();
        _http.Enqueue(json);

        var status = await client.GetOrderStatusAsync("some-order", "hy", CancellationToken.None);

        status.ErrorCode.Should().Be(expectedError);
        status.OrderStatus.Should().Be(expectedStatus);
        status.AuthRefNum.Should().Be(expectedRef);
        _http.Requests[0].PathAndQuery.Should().Be("/payment/rest/getOrderStatusExtended.do");
    }

    /// <summary>The refunded total is read from <c>paymentAmountInfo</c>, as a number or a numeric string, and is null when absent.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_ReadsRefundedAmountFromPaymentAmountInfoAsync()
    {
        var client = CreateClient();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":1500}}""");
        (await client.GetOrderStatusAsync("order-9", null, CancellationToken.None)).RefundedAmount.Should().Be(1500);

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":"2500"}}""");
        (await client.GetOrderStatusAsync("order-9", null, CancellationToken.None)).RefundedAmount.Should().Be(2500);

        _http.Enqueue("""{"errorCode":0,"orderStatus":2}""");
        (await client.GetOrderStatusAsync("order-9", null, CancellationToken.None)).RefundedAmount.Should().BeNull();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":"none"}""");
        (await client.GetOrderStatusAsync("order-9", null, CancellationToken.None)).RefundedAmount.Should().BeNull();
    }

    /// <summary>
    /// The deposited total is read from <c>paymentAmountInfo</c>, as a number or a numeric string, and is null when
    /// absent.
    /// </summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_ReadsDepositedAmountFromPaymentAmountInfoAsync()
    {
        var client = CreateClient();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"amount":900,"paymentAmountInfo":{"depositedAmount":1500}}""");
        var number = await client.GetOrderStatusAsync("order-9", null, CancellationToken.None);
        number.DepositedAmount.Should().Be(1500);
        number.Amount.Should().Be(900);

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"depositedAmount":"2500"}}""");
        (await client.GetOrderStatusAsync("order-9", null, CancellationToken.None)).DepositedAmount.Should().Be(2500);

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"amount":900}""");
        (await client.GetOrderStatusAsync("order-9", null, CancellationToken.None)).DepositedAmount.Should().BeNull();
    }

    /// <summary>
    /// A refunded total that is there but not a whole number is flagged unreadable, while an absent or null one is
    /// not.
    /// </summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetOrderStatusAsync_FlagsAPresentButUnreadableRefundedAmountAsync()
    {
        var client = CreateClient();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":"abc"}}""");
        var text = await client.GetOrderStatusAsync("order-9", null, CancellationToken.None);
        text.RefundedAmountUnreadable.Should().BeTrue();
        text.RefundedAmount.Should().BeNull();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":10.5}}""");
        var fraction = await client.GetOrderStatusAsync("order-9", null, CancellationToken.None);
        fraction.RefundedAmountUnreadable.Should().BeTrue();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":null}}""");
        var nullTotal = await client.GetOrderStatusAsync("order-9", null, CancellationToken.None);
        nullTotal.RefundedAmountUnreadable.Should().BeFalse();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"depositedAmount":5}}""");
        var absent = await client.GetOrderStatusAsync("order-9", null, CancellationToken.None);
        absent.RefundedAmountUnreadable.Should().BeFalse();

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":"2500"}}""");
        var numeric = await client.GetOrderStatusAsync("order-9", null, CancellationToken.None);
        numeric.RefundedAmountUnreadable.Should().BeFalse();
    }

    /// <summary>Reverse async, sends the order id to reverse.do and throws on a non-zero error code.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task ReverseAsync_SendsOrderId_ThrowsOnErrorAsync()
    {
        var client = CreateClient();
        _http.Enqueue("""{"errorCode":0}""");
        await client.ReverseAsync("order-9", CancellationToken.None);
        _http.Requests[0].PathAndQuery.Should().Be("/payment/rest/reverse.do");
        _http.Requests[0].Body.Should().Contain("orderId=order-9");

        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied"}""");
        var act = () => client.ReverseAsync("order-9", CancellationToken.None);
        (await act.Should().ThrowAsync<InecobankApiException>()).Which.GatewayCode.Should().Be(5);
    }

    /// <summary>Refund async, sends order id and minor amount, throws on error.</summary>
    [Fact]
    public async Task RefundAsync_SendsOrderIdAndMinorAmount_ThrowsOnError()
    {
        var client = CreateClient();
        _http.Enqueue("""{"errorCode":0}""");
        await client.RefundAsync("order-9", 5000, CancellationToken.None);
        _http.Requests[0].PathAndQuery.Should().Be("/payment/rest/refund.do");
        _http.Requests[0].Body.Should().Contain("orderId=order-9").And.Contain("amount=5000");

        _http.Enqueue("""{"errorCode":7,"errorMessage":"System error"}""");
        var act = () => client.RefundAsync("order-9", 5000, CancellationToken.None);
        (await act.Should().ThrowAsync<InecobankApiException>()).Which.GatewayCode.Should().Be(7);
    }

    // The live gateway answers ordinary business outcomes with a 500 and a JSON body that names
    // the problem, so the status alone is not the verdict and the body is read first. What this
    // test protects: a response this client cannot make sense of
    // must still surface as its own exception type, naming the endpoint, with the underlying
    // failure attached rather than thrown raw at the caller. The status code is asserted too,
    // because when the body explains nothing the status is the only diagnostic left.
    /// <summary>Non-success status with an unreadable body: the failure is wrapped and reports the status.</summary>
    [Fact]
    public async Task RegisterOrderAsync_NonSuccessStatusWithAnUnreadableBody_WrapsTheFailureAndReportsTheStatus()
    {
        var client = CreateClient();
        _http.Enqueue(HttpStatusCode.BadGateway, "<html>upstream error</html>");

        var act = () => client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r", null, null, 1800),
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InecobankApiException>();
        ex.Which.InnerException.Should().BeAssignableTo<JsonException>();
        ex.Which.Message.Should().Contain(InecobankEndpoints.Register).And.Contain("502");
    }

    /// <summary>Non-JSON response body: the parse failure is wrapped rather than thrown raw.</summary>
    [Fact]
    public async Task RegisterOrderAsync_NonJsonResponseBody_WrapsJsonExceptionRatherThanThrowingItRaw()
    {
        var client = CreateClient();
        _http.Enqueue("this is not json");

        var act = () => client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r", null, null, 1800),
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InecobankApiException>();
        // JsonDocument.Parse throws JsonReaderException (a JsonException subclass) for
        // malformed syntax; assert the documented base type, not one specific derived type.
        ex.Which.InnerException.Should().BeAssignableTo<System.Text.Json.JsonException>();
        ex.Which.Message.Should().Contain(InecobankEndpoints.Register);
    }

    /// <summary>A payment page address on another host is refused, so the payer is never redirected off the gateway.</summary>
    /// <param name="formUrl">The address the stand-in bank returns.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("https://evil.example.com/pay")]
    [InlineData("http://testpg.example.am/pay")]
    [InlineData("https://merchant:pw@testpg.example.am/pay")]
    [InlineData("https://testpg.example.am.evil.example.com/pay")]
    [InlineData("/pay")]
    public async Task RegisterOrderAsync_RefusesAPaymentPageOutsideTheConfiguredGatewayAsync(string formUrl)
    {
        var client = CreateClient();
        _http.Enqueue($$"""{"orderId":"o1","formUrl":"{{formUrl}}"}""");

        var act = () => client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r", null, null, 1800),
            CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InecobankApiException>();
        ex.Which.Message.Should().NotContain("evil");
    }

    /// <summary>Operations, never log the configured merchant credentials.</summary>
    [Fact]
    public async Task Operations_NeverLogTheConfiguredMerchantCredentials()
    {
        var options = new InecobankClientOptions(
            "https://testpg.example.am", "very-secret-merchant-username", "very-secret-merchant-password");
        var logger = new CapturingLogger();
        var client = new InecobankApiClient(
            CreateHttpClient(), new PluginHttp(TimeProvider.System), options, logger);

        _http.Enqueue("""{"orderId":"o1","formUrl":"https://testpg.example.am/pay"}""");
        await client.RegisterOrderAsync(
            new InecobankOrderRegistration("INV1-1", 100, "051", "https://x/r", "Invoice #1", "hy", 1800),
            CancellationToken.None);

        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"authRefNum":"ref-1"}""");
        await client.GetOrderStatusAsync("gw-order-1", "hy", CancellationToken.None);

        _http.Enqueue("""{"errorCode":0}""");
        await client.RefundAsync("gw-order-1", 500, CancellationToken.None);

        // Also exercise a failure path (wrapped in InecobankApiException per the tests above):
        // credentials must not leak into an exception message or a log call about it either.
        _http.Enqueue(HttpStatusCode.InternalServerError, "boom");
        await Assert.ThrowsAsync<InecobankApiException>(() => client.RefundAsync(
            "gw-order-1", 500, CancellationToken.None));

        var everythingLogged = logger.Messages.Concat(logger.Scopes).ToList();
        everythingLogged.Should().NotBeEmpty("the happy-path calls above do log informational messages");
        everythingLogged.Should().NotContain(m => m.Contains(options.UserName, StringComparison.Ordinal));
        everythingLogged.Should().NotContain(m => m.Contains(options.Password, StringComparison.Ordinal));
    }
}
