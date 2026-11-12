using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Payment;
using Innovayse.Hostpanel.Plugins.Inecobank.Application;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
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
    [InlineData(3, GatewayPaymentState.Pending)]
    [InlineData(4, GatewayPaymentState.Pending)]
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

    /// <summary>A refunded order or a reversed hold is never reported as declined: Declined would let a new session open against money that moved.</summary>
    /// <param name="orderStatus">The gateway order status number, 3 reversed or 4 refunded.</param>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task GetStatusAsync_RefundedOrReversed_IsNeverDeclinedAsync(int orderStatus)
    {
        var gateway = CreateGateway();
        _http.Enqueue($$"""{"errorCode":0,"orderStatus":{{orderStatus}}}""");

        var status = await gateway.GetStatusAsync("gw-1", CancellationToken.None);

        status.State.Should().Be(GatewayPaymentState.Pending);
        status.TransactionId.Should().BeNull();
        status.RawStatus.Should().Be($"orderStatus:{orderStatus}");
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
        ex.ErrorCode.Should().Be(5);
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
        ex.ErrorCode.Should().Be(InecobankApiException.TransportFailure);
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

        (await act.Should().ThrowAsync<InecobankApiException>()).Which.ErrorCode.Should().Be(2);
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

    /// <summary>A reverse the bank refuses is not cancellable when the order is still not reversed.</summary>
    /// <returns>A task that completes when the assertions have run.</returns>
    [Fact]
    public async Task CancelPaymentAsync_ReverseRefused_IsNotCancellableAsync()
    {
        var gateway = CreateGateway();
        _http.Enqueue("""{"errorCode":0,"orderStatus":0}""");
        _http.Enqueue("""{"errorCode":5,"errorMessage":"Access denied"}""");
        _http.Enqueue("""{"errorCode":0,"orderStatus":0}""");

        var result = await gateway.CancelPaymentAsync("gw-4", CancellationToken.None);

        result.Should().Be(new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null));
        _http.Requests.Select(call => call.PathAndQuery).Should().Equal(
            "/payment/rest/getOrderStatusExtended.do", "/payment/rest/reverse.do", "/payment/rest/getOrderStatusExtended.do");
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

        (await act.Should().ThrowAsync<InecobankApiException>()).Which.ErrorCode.Should().BeNegative();
    }
}
