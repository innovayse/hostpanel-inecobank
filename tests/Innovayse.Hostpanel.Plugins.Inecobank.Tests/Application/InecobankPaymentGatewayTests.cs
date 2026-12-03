using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Payment;
using Innovayse.Hostpanel.Plugins.Inecobank.Application;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Exceptions;
using Innovayse.Hostpanel.Plugins.Inecobank.Tests.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Application;

/// <summary>Tests for <see cref="InecobankPaymentGateway"/> config handling and status mapping.</summary>
public class InecobankPaymentGatewayTests : IAsyncLifetime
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

    /// <summary>Builds a configuration holding valid gateway settings.</summary>
    /// <param name="overrides">Settings that replace or add to the defaults.</param>
    /// <returns>The configuration.</returns>
    private static IConfiguration BuildConfig(Dictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["integration:inecobank:gateway_url"] = "https://testpg.example.am",
            ["integration:inecobank:username"] = "merchant-api",
            ["integration:inecobank:password"] = "secret-pw",
        };
        foreach (var (k, v) in overrides ?? [])
        {
            values[k] = v;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    /// <summary>Builds a gateway wired to the stub gateway.</summary>
    /// <param name="configOverrides">Settings that replace or add to the defaults.</param>
    /// <param name="log">The logger that keeps the lines of the gateway; a logger that drops them when null.</param>
    /// <returns>The gateway under test.</returns>
    private InecobankPaymentGateway CreateGateway(
        Dictionary<string, string?>? configOverrides = null, CapturingLogger? log = null)
    {
        return new InecobankPaymentGateway(
            BuildConfig(configOverrides),
            log is null ? NullLogger<InecobankPaymentGateway>.Instance : new TypedLogger(log),
            CreateHttpClient(),
            TimeProvider.System);
    }

    /// <summary>Create payment async, uses configured currency defaults.</summary>
    [Fact]
    public async Task CreatePaymentAsync_UsesConfiguredCurrencyDefaults()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"orderId":"gw-1","formUrl":"https://testpg.example.am/pay?mdOrder=gw-1"}""");

        var session = await gateway.CreatePaymentAsync(
            new PaymentInstruction("INV7-1755850000", 120000, "https://portal/result?invoice=7", "Invoice #7", null),
            CancellationToken.None);

        session.Should().Be(new PaymentSession("gw-1", "https://testpg.example.am/pay?mdOrder=gw-1"));
        _http.Requests[0].Body.Should().Contain("currency=051").And.Contain("language=hy");
    }

    /// <summary>Currency code, defaults to051 amd.</summary>
    [Fact]
    public void CurrencyCode_DefaultsTo051Amd()
    {
        var gateway = CreateGateway();

        gateway.CurrencyCode.Should().Be("051");
    }

    /// <summary>Currency code, uses configured value.</summary>
    [Fact]
    public void CurrencyCode_UsesConfiguredValue()
    {
        var gateway = CreateGateway(new() { ["integration:inecobank:currency"] = "840" });

        gateway.CurrencyCode.Should().Be("840");
    }

    /// <summary>A currency the plugin does not offer is reported as matching no invoice and refused before any request.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task UnsupportedCurrency_MatchesNoInvoiceAndIsRefusedAsync()
    {
        var gateway = CreateGateway(new() { ["integration:inecobank:currency"] = "392" });

        gateway.CurrencyCode.Should().Be("000");
        var act = () => gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, "https://portal/r", null, null), CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();
        _http.Requests.Should().BeEmpty();
    }

    /// <summary>Create payment async, missing required config, throws.</summary>
    [Fact]
    public async Task CreatePaymentAsync_MissingRequiredConfig_Throws()
    {
        var gateway = CreateGateway(new() { ["integration:inecobank:username"] = null });

        var act = () => gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, "https://portal/r", null, null), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>Get status async, maps order status.</summary>
    /// <param name="orderStatus">The gateway order status number.</param>
    /// <param name="expected">The payment state it should map to.</param>
    [Theory]
    [InlineData(2, GatewayPaymentState.Paid)]
    [InlineData(0, GatewayPaymentState.Pending)]
    [InlineData(1, GatewayPaymentState.Pending)]
    [InlineData(5, GatewayPaymentState.Pending)]
    [InlineData(3, GatewayPaymentState.Declined)]
    [InlineData(4, GatewayPaymentState.Declined)]
    [InlineData(6, GatewayPaymentState.Declined)]
    public async Task GetStatusAsync_MapsOrderStatus(int orderStatus, GatewayPaymentState expected)
    {
        var gateway = CreateGateway();
        _http.Enqueue($$$"""
            {
              "errorCode":0,
              "orderStatus":{{{orderStatus}}},
              "authRefNum":"ref-1",
              "amount":120000,
              "currency":"051",
              "paymentAmountInfo":{"depositedAmount":120000}
            }
            """);

        var status = await gateway.GetStatusAsync("gw-1", CancellationToken.None);

        status.State.Should().Be(expected);
        if (expected == GatewayPaymentState.Paid)
        {
            status.TransactionId.Should().Be("ref-1");
        }
    }

    /// <summary>A reversed hold and a refunded order are declined, never the charge-back state, and carry no failure reason.</summary>
    /// <param name="orderStatus">The gateway order status number, 3 reversed or 4 refunded.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task GetStatusAsync_ReversedOrRefunded_IsDeclinedNotReversedAsync(int orderStatus)
    {
        var gateway = CreateGateway();
        _http.Enqueue($$"""{"errorCode":0,"orderStatus":{{orderStatus}}}""");

        var status = await gateway.GetStatusAsync("gw-1", CancellationToken.None);

        status.State.Should().Be(GatewayPaymentState.Declined);
        status.TransactionId.Should().BeNull();
        status.FailureReason.Should().BeNull();
        status.RawStatus.Should().Be($"orderStatus:{orderStatus}");
    }

    /// <summary>An issuer refusal is declined with the generic portable reason and no gateway text.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetStatusAsync_AuthorizationDeclined_CarriesTheGenericFailureReasonAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":6}""");

        var status = await gateway.GetStatusAsync("gw-1", CancellationToken.None);

        status.State.Should().Be(GatewayPaymentState.Declined);
        status.FailureReason.Should().Be(PaymentFailureReason.Declined);
    }

    /// <summary>A gateway address that is not an absolute https origin without credentials is refused before any request.</summary>
    /// <param name="url">The saved gateway address.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("http://testpg.example.am")]
    [InlineData("testpg.example.am")]
    [InlineData("ftp://testpg.example.am")]
    [InlineData("https://merchant:pw@testpg.example.am")]
    [InlineData("https://merchant@testpg.example.am")]
    public async Task CreatePaymentAsync_RefusesAGatewayAddressThatIsNotAnHttpsOriginAsync(string url)
    {
        var gateway = CreateGateway(new() { ["integration:inecobank:gateway_url"] = url });

        var act = () => gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, "https://portal/r", null, null), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InvalidOperationException>();
        ex.Which.Message.Should().NotContain("merchant").And.NotContain("testpg");
        _http.Requests.Should().BeEmpty();
    }

    /// <summary>Get status async, unknown order, error code6, is declined, not thrown.</summary>
    [Fact]
    public async Task GetStatusAsync_UnknownOrder_ErrorCode6_IsDeclined_NotThrown()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":6,"errorMessage":"Unregistered OrderId"}""");

        var status = await gateway.GetStatusAsync("bogus", CancellationToken.None);

        status.State.Should().Be(GatewayPaymentState.Declined);
    }

    /// <summary>Get status async, access denied, error code5, throws.</summary>
    [Fact]
    public async Task GetStatusAsync_AccessDenied_ErrorCode5_Throws()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied"}""");

        var act = () => gateway.GetStatusAsync("gw-1", CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<InecobankApiException>()).Which;
        ex.GatewayCode.Should().Be(5);
        ex.Message.Should().NotContain("Access denied");
    }

    /// <summary>
    /// A deposited order is paid only on <c>paymentAmountInfo.depositedAmount</c> above zero and a three-digit
    /// currency the plugin offers. A registered order amount alone, a zero or negative deposit, a missing or other
    /// currency is held as pending with a warning, never paid.
    /// </summary>
    /// <param name="body">The status answer of the gateway.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "amount":120000,"currency":"051"
        }
        """)]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "amount":120000,"currency":"051",
          "paymentAmountInfo":{"depositedAmount":0}
        }
        """)]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "currency":"051",
          "paymentAmountInfo":{"depositedAmount":-100}
        }
        """)]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "paymentAmountInfo":{"depositedAmount":120000}
        }
        """)]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "currency":"999",
          "paymentAmountInfo":{"depositedAmount":120000}
        }
        """)]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "currency":"51",
          "paymentAmountInfo":{"depositedAmount":120000}
        }
        """)]
    [InlineData("""
        {
          "errorCode":0,
          "orderStatus":2,
          "authRefNum":"ref-1",
          "currency":"AMD",
          "paymentAmountInfo":{"depositedAmount":120000}
        }
        """)]
    public async Task GetStatusAsync_DepositedWithoutADepositedAmountOrAKnownCurrency_IsPending(string body)
    {
        var log = new CapturingLogger();
        var gateway = CreateGateway(log: log);
        _http.Enqueue(body);

        var status = await gateway.GetStatusAsync("gw-1", CancellationToken.None);

        status.State.Should().Be(GatewayPaymentState.Pending);
        status.TransactionId.Should().BeNull();
        status.AmountMinor.Should().BeNull();
        status.Currency.Should().BeNull();
        log.Messages.Should().ContainSingle(message => message.Contains("held as pending"));
    }

    /// <summary>
    /// The paid amount is the deposited one, even when the registered order amount is different, and no warning is
    /// logged.
    /// </summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetStatusAsync_DepositedReportsTheDepositedAmountAndLogsNoWarning()
    {
        var log = new CapturingLogger();
        var gateway = CreateGateway(log: log);
        _http.Enqueue("""
            {
              "errorCode":0,
              "orderStatus":2,
              "amount":150000,
              "currency":"051",
              "paymentAmountInfo":{"depositedAmount":120000}
            }
            """);

        var status = await gateway.GetStatusAsync("gw-1", CancellationToken.None);

        status.State.Should().Be(GatewayPaymentState.Paid);
        status.AmountMinor.Should().Be(120000);
        status.Currency.Should().Be("051");
        log.Messages.Should().NotContain(message => message.Contains("held as pending"));
    }

    /// <summary>Get status async, paid without auth ref num, falls back to gateway order id.</summary>
    [Fact]
    public async Task GetStatusAsync_PaidWithoutAuthRefNum_FallsBackToGatewayOrderId()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""
            {
              "errorCode":0,
              "orderStatus":2,
              "amount":120000,
              "currency":"051",
              "paymentAmountInfo":{"depositedAmount":120000}
            }
            """);

        var status = await gateway.GetStatusAsync("gw-9", CancellationToken.None);

        status.TransactionId.Should().Be("gw-9");
    }

    /// <summary>Refund async, returns gateway order id as reference.</summary>
    [Fact]
    public async Task RefundAsync_ReturnsGatewayOrderIdAsReference()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":0}}""");
        _http.Enqueue("""{"errorCode":0}""");

        var reference = await gateway.RefundAsync("gw-3", 5000, CancellationToken.None);

        reference.Should().Be("gw-3");
        _http.Requests.Should().HaveCount(2);
        _http.Requests[0].PathAndQuery.Should().EndWith("/payment/rest/getOrderStatusExtended.do");
        _http.Requests[1].PathAndQuery.Should().EndWith("/payment/rest/refund.do");
    }

    /// <summary>The refund overload with a refund id reads the status first and refunds when nothing was refunded yet.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WithRefundId_RefundsWhenNothingRefundedYetAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"depositedAmount":5000,"refundedAmount":0}}""");
        _http.Enqueue("""{"errorCode":0}""");

        var reference = await gateway.RefundAsync(new RefundInstruction("gw-3", 5000, "refund-1", 0), CancellationToken.None);

        reference.Should().Be("gw-3");
        _http.Requests.Select(call => call.PathAndQuery).Should().Equal(
            "/payment/rest/getOrderStatusExtended.do", "/payment/rest/refund.do");
        _http.Requests[1].Body.Should().Contain("orderId=gw-3").And.Contain("amount=5000");
    }

    /// <summary>
    /// A refunded total that is present but not a whole number cannot be compared: the call throws and no refund is
    /// sent.
    /// </summary>
    /// <param name="refunded">The JSON text of the refundedAmount value.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("\"abc\"")]
    [InlineData("10.5")]
    [InlineData("true")]
    public async Task RefundAsync_WithAnUnreadableRefundedTotal_ThrowsAndSendsNothingAsync(string refunded)
    {
        var gateway = CreateGateway();
        _http.Enqueue($$$"""
            {
              "errorCode":0,
              "orderStatus":2,
              "paymentAmountInfo":{"depositedAmount":5000,"refundedAmount":{{{refunded}}}}
            }
            """);

        var act = () => gateway.RefundAsync(new RefundInstruction("gw-3", 3000, "refund-1", 0), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<InecobankApiException>()).Which;
        ex.Kind.Should().Be(InecobankFailureKind.Transport);
        _http.Requests.Select(call => call.PathAndQuery).Should().Equal("/payment/rest/getOrderStatusExtended.do");
    }

    /// <summary>A refund total that overflows when added to the amount throws before anything is sent.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WhenTheSumOverflows_ThrowsAndSendsNothingAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":0}}""");

        var instruction = new RefundInstruction("gw-3", 3000, "refund-1", long.MaxValue);
        var act = () => gateway.RefundAsync(instruction, CancellationToken.None);

        await act.Should().ThrowAsync<OverflowException>();
        _http.Requests.Should().ContainSingle();
    }

    /// <summary>A repeat of a refund the bank already applied is skipped and answers the same reference, so the money moves once.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WhenRefundedAmountCoversTheAmount_SkipsTheRefundAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"depositedAmount":0,"refundedAmount":5000}}""");

        var reference = await gateway.RefundAsync(new RefundInstruction("gw-3", 5000, "refund-1", 0), CancellationToken.None);

        reference.Should().Be("gw-3");
        _http.Requests.Should().ContainSingle().Which.PathAndQuery.Should().EndWith("/getOrderStatusExtended.do");
    }

    /// <summary>A first partial refund is sent when the bank reports nothing refunded and the host recorded nothing.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_FirstPartial_IsSentAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":0}}""");
        _http.Enqueue("""{"errorCode":0}""");

        await gateway.RefundAsync(new RefundInstruction("gw-3", 3000, "refund-1", 0), CancellationToken.None);

        _http.Requests.Select(call => call.PathAndQuery).Should().Equal(
            "/payment/rest/getOrderStatusExtended.do", "/payment/rest/refund.do");
        _http.Requests[1].Body.Should().Contain("amount=3000");
    }

    /// <summary>A second partial refund smaller than the first is sent: the bank's total is below the earlier total plus this amount.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_SecondSmallerPartial_IsSentAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":3000}}""");
        _http.Enqueue("""{"errorCode":0}""");

        await gateway.RefundAsync(new RefundInstruction("gw-3", 1000, "refund-2", 3000), CancellationToken.None);

        _http.Requests.Select(call => call.PathAndQuery).Should().Equal(
            "/payment/rest/getOrderStatusExtended.do", "/payment/rest/refund.do");
        _http.Requests[1].Body.Should().Contain("amount=1000");
    }

    /// <summary>A retry of the second partial refund is skipped: the bank's total already reaches the earlier total plus the amount.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_RetryOfSecondPartial_IsSkippedAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":2,"paymentAmountInfo":{"refundedAmount":4000}}""");

        var reference = await gateway.RefundAsync(new RefundInstruction("gw-3", 1000, "refund-2", 3000), CancellationToken.None);

        reference.Should().Be("gw-3");
        _http.Requests.Should().ContainSingle().Which.PathAndQuery.Should().EndWith("/getOrderStatusExtended.do");
    }

    /// <summary>A refunded order that reports no amount block counts as refunded in full.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WhenOrderIsRefundedWithoutAmountBlock_SkipsTheRefundAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":4,"amount":5000}""");

        await gateway.RefundAsync(new RefundInstruction("gw-3", 5000, "refund-1", 0), CancellationToken.None);

        _http.Requests.Should().ContainSingle();
    }

    /// <summary>When the status cannot be read the refund is not attempted blind.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAsync_WhenStatusIsAnError_ThrowsWithoutRefundingAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":2,"errorMessage":"Order is not in the right state"}""");

        var act = () => gateway.RefundAsync(new RefundInstruction("gw-3", 5000, "refund-1", 0), CancellationToken.None);

        (await act.Should().ThrowAsync<InecobankApiException>()).Which.GatewayCode.Should().Be(2);
        _http.Requests.Should().ContainSingle();
    }

    /// <summary>The plugin opts in to cancelling an unsettled payment.</summary>
    [Fact]
    public void Gateway_IsACancelPlugin()
    {
        CreateGateway().Should().BeAssignableTo<IPaymentCancelPlugin>();
    }

    /// <summary>An unpaid or authorized order is reversed and reported as cancelled.</summary>
    /// <param name="orderStatus">The gateway order status of an order that holds or may hold funds.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task CancelPaymentAsync_OpenOrder_ReversesItAsync(int orderStatus)
    {
        var gateway = CreateGateway();
        _http.Enqueue($$"""{"errorCode":0,"orderStatus":{{orderStatus}}}""");
        _http.Enqueue("""{"errorCode":0}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Should().Be(new PaymentCancelResult(PaymentCancelOutcome.Cancelled, "gw-4"));
        _http.Requests.Select(call => call.PathAndQuery).Should().Equal(
            "/payment/rest/getOrderStatusExtended.do", "/payment/rest/reverse.do");
        _http.Requests[1].Body.Should().Contain("orderId=gw-4");
    }

    /// <summary>An order whose hold was already reversed answers already cancelled and sends nothing more.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_AlreadyReversed_IsIdempotentAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":3}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Outcome.Should().Be(PaymentCancelOutcome.AlreadyCancelled);
        _http.Requests.Should().ContainSingle();
    }

    /// <summary>Deposited, refunded and declined orders cannot be cancelled, and no reverse is sent.</summary>
    /// <param name="orderStatus">The gateway order status.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    public async Task CancelPaymentAsync_SettledOrDeadOrder_IsNotCancellableAsync(int orderStatus)
    {
        var gateway = CreateGateway();
        _http.Enqueue($$"""{"errorCode":0,"orderStatus":{{orderStatus}}}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Should().Be(new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null));
        _http.Requests.Should().ContainSingle();
    }

    /// <summary>An order id the bank does not know is not cancellable rather than an error.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_UnknownOrder_IsNotCancellableAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue(System.Net.HttpStatusCode.InternalServerError, """{"message":"Wrong order id","code":"9500"}""");

        var result = await gateway.CancelPaymentAsync("gw-x", CancellationToken.None);

        result.Outcome.Should().Be(PaymentCancelOutcome.NotCancellable);
        _http.Requests.Should().ContainSingle();
    }

    /// <summary>
    /// A reverse the bank refuses while the order is still open is rethrown with the gateway code and without the
    /// gateway's text, because the cause is not known and an answer would hide it.
    /// </summary>
    /// <param name="orderStatus">The status of the order on the second read: registered, held or in 3-D Secure.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task CancelPaymentAsync_ReverseRefusedAndOrderStillOpen_RethrowsTheRefusalAsync(int orderStatus)
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":0}""");
        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied"}""");
        _http.Enqueue($$"""{"errorCode":0,"orderStatus":{{orderStatus}}}""");

        var act = () => gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<InecobankApiException>()).Which;
        ex.Kind.Should().Be(InecobankFailureKind.Gateway);
        ex.GatewayCode.Should().Be(5);
        ex.Message.Should().NotContain("Access denied");
        _http.Requests.Select(call => call.PathAndQuery).Should().Equal(
            "/payment/rest/getOrderStatusExtended.do", "/payment/rest/reverse.do", "/payment/rest/getOrderStatusExtended.do");
    }

    /// <summary>A reverse the bank refuses is not cancellable when the order was settled in the meantime.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_ReverseRefusedAndOrderNowDeposited_IsNotCancellableAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":0}""");
        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied"}""");
        _http.Enqueue("""{"errorCode":0,"orderStatus":2}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Should().Be(new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null));
    }

    /// <summary>A reverse the bank refuses because a concurrent reverse won is reported as already cancelled.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_ReverseRefusedButOrderNowReversed_IsAlreadyCancelledAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":1}""");
        _http.Enqueue("""{"errorCode":7,"errorMessage":"System error"}""");
        _http.Enqueue("""{"errorCode":0,"orderStatus":3}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Should().Be(new PaymentCancelResult(PaymentCancelOutcome.AlreadyCancelled, "gw-4"));
    }

    /// <summary>A transport failure leaves the outcome unknown, so it throws instead of answering.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_TransportFailure_ThrowsAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":1}""");
        _http.Enqueue(System.Net.HttpStatusCode.BadGateway, "not json", "text/plain");

        var act = () => gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        (await act.Should().ThrowAsync<InecobankApiException>()).Which.Kind.Should().NotBe(InecobankFailureKind.Gateway);
    }

    /// <summary>A return address that is not an absolute https address is refused before the gateway is called.</summary>
    /// <param name="returnUrl">The refused return address.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("http://portal/r")]
    [InlineData("/relative/path")]
    [InlineData("https://user:pw@portal/r")]
    [InlineData("")]
    public async Task CreatePaymentAsync_RefusesAReturnAddressThatIsNotAbsoluteHttpsAsync(string returnUrl)
    {
        var gateway = CreateGateway();

        var act = () => gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, returnUrl, null, null), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        _http.Requests.Should().BeEmpty();
    }

    /// <summary>A null instruction is refused before the gateway is called.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CreatePaymentAsync_RefusesANullInstructionAsync()
    {
        var gateway = CreateGateway();

        var act = () => gateway.CreatePaymentAsync(null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
        _http.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// A gateway address that is an IP address, <c>localhost</c>, a single label name, or carries a path, a query or a
    /// fragment is refused before any request, and the refusal never echoes the address.
    /// </summary>
    /// <param name="url">The saved gateway address.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("https://203.0.113.7")]
    [InlineData("https://[2001:db8::1]")]
    [InlineData("https://localhost")]
    [InlineData("https://pg.localhost")]
    [InlineData("https://pgbank")]
    [InlineData("https://testpg.example.am/pay")]
    [InlineData("https://testpg.example.am/?x=1")]
    [InlineData("https://testpg.example.am/#frag")]
    public async Task CreatePaymentAsync_RefusesAGatewayAddressThatIsNotAPublicOriginAsync(string url)
    {
        var gateway = CreateGateway(new() { ["integration:inecobank:gateway_url"] = url });

        var act = () => gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, "https://portal/r", null, null), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InvalidOperationException>();
        ex.Which.Message.Should().NotContain("203.0.113.7").And.NotContain("localhost").And.NotContain("testpg");
        _http.Requests.Should().BeEmpty();
    }

    /// <summary>A gateway address that already carries the REST path gets the message that names the mistake.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CreatePaymentAsync_NamesTheRestPathWhenTheAddressCarriesItAsync()
    {
        var gateway = CreateGateway(new() { ["integration:inecobank:gateway_url"] = "https://testpg.example.am/payment/rest" });

        var act = () => gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, "https://portal/r", null, null), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<InvalidOperationException>();
        ex.Which.Message.Should().Contain("/payment/rest");
        _http.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// The payment page language is the payer's when the page offers it, else the saved one, else Armenian, and the
    /// older Armenian code is read as Armenian.
    /// </summary>
    /// <param name="payerLanguage">The language of the payment instruction.</param>
    /// <param name="savedLanguage">The saved language setting, or null for none.</param>
    /// <param name="expected">The language sent to the gateway.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData("ru", null, "ru")]
    [InlineData("RU", "en", "ru")]
    [InlineData(null, "en", "en")]
    [InlineData("de", "en", "en")]
    [InlineData("de", "xx", "hy")]
    [InlineData(null, null, "hy")]
    [InlineData("am", null, "hy")]
    public async Task CreatePaymentAsync_MapsThePageLanguageAsync(string? payerLanguage, string? savedLanguage, string expected)
    {
        var overrides = new Dictionary<string, string?> { ["integration:inecobank:language"] = savedLanguage };
        var gateway = CreateGateway(overrides);
        _http.Enqueue("""{"orderId":"gw-1","formUrl":"https://testpg.example.am/pay?mdOrder=gw-1"}""");

        await gateway.CreatePaymentAsync(
            new PaymentInstruction("INV1-1", 100, "https://portal/r", null, payerLanguage), CancellationToken.None);

        _http.Requests[0].Body.Should().Contain($"language={expected}");
    }

    /// <summary>A refusal of the status question is logged by its code alone: the gateway's text appears in no log line.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task GetStatusAsync_WhenRefused_LogsTheCodeButNotTheGatewayTextAsync()
    {
        var log = new CapturingLogger();
        var gateway = CreateGateway(log: log);
        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied secret-detail"}""");

        var act = () => gateway.GetStatusAsync("gw-1", CancellationToken.None);

        await act.Should().ThrowAsync<InecobankApiException>();
        log.Messages.Should().Contain(message => message.Contains('5'));
        log.Messages.Should().NotContain(message => message.Contains("secret-detail") || message.Contains("Access denied"));
    }

    /// <summary>The same holds for a refund whose status read is refused, and for a refused reversal.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task RefundAndReverse_WhenRefused_LogNoGatewayTextAsync()
    {
        var log = new CapturingLogger();
        var gateway = CreateGateway(log: log);
        _http.Enqueue("""{"errorCode":2,"errorMessage":"Wrong state secret-detail"}""");
        _http.Enqueue("""{"errorCode":0,"orderStatus":0}""");
        _http.Enqueue("""{"errorCode":7,"errorMessage":"System error secret-detail"}""");
        _http.Enqueue("""{"errorCode":0,"orderStatus":3}""");

        var refund = () => gateway.RefundAsync(new RefundInstruction("gw-1", 100, "refund-1", 0), CancellationToken.None);
        await refund.Should().ThrowAsync<InecobankApiException>();
        await gateway.CancelPaymentAsync("gw-1", CancellationToken.None);

        log.Messages.Should().NotBeEmpty();
        log.Messages.Should().NotContain(message => message.Contains("secret-detail"));
    }

    /// <summary>A refund for an order the gateway does not know is refused without being sent, whichever code says so.</summary>
    /// <param name="status">The HTTP status of the gateway's answer.</param>
    /// <param name="body">The answer.</param>
    /// <param name="code">The gateway code the refusal carries.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData(200, """{"errorCode":6,"errorMessage":"Unregistered orderId"}""", 6)]
    [InlineData(500, """{"message":"Wrong order id","code":"9500"}""", 9500)]
    public async Task RefundAsync_ForAnUnknownOrder_ThrowsWithoutRefundingAsync(int status, string body, int code)
    {
        var gateway = CreateGateway();
        _http.Enqueue((System.Net.HttpStatusCode)status, body);

        var act = () => gateway.RefundAsync(new RefundInstruction("gw-x", 5000, "refund-1", 0), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<InecobankApiException>()).Which;
        ex.Kind.Should().Be(InecobankFailureKind.Gateway);
        ex.GatewayCode.Should().Be(code);
        ex.Message.Should().Contain("nothing to refund");
        _http.Requests.Should().ContainSingle();
    }

    /// <summary>A refused reversal for an order the gateway no longer knows is not cancellable.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_ReverseRefusedAndOrderNowUnknown_IsNotCancellableAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":0}""");
        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied"}""");
        _http.Enqueue(System.Net.HttpStatusCode.InternalServerError, """{"message":"Wrong order id","code":"9500"}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Should().Be(new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null));
    }

    /// <summary>A blank order id is refused before the gateway is asked to cancel it.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_RefusesABlankOrderIdAsync()
    {
        var gateway = CreateGateway();

        var act = () => gateway.CancelPaymentAsync(" ", CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        _http.Requests.Should().BeEmpty();
    }
}
