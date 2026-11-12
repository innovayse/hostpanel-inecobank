using System.Globalization;
using Hostpanel.Sdk.Base;
using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Http;
using Hostpanel.Sdk.Plugins.Payment;
using Innovayse.Hostpanel.Plugins.Inecobank.Application.Interfaces;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Application;

/// <summary>
/// Inecobank (Armenian Card) hosted-payment-page gateway plugin: the entry point named in <c>plugin.json</c>. It
/// holds the payment use cases (create, status, refund, cancel) against <see cref="IInecobankApi"/> and is the one
/// place that composes the Infrastructure client, since the host builds the plugin from its configuration.
/// Configured from the admin Integrations page via <c>integration:inecobank:*</c> settings.
/// </summary>
public sealed class InecobankPaymentGateway : PaymentGatewayBase, IPaymentCancelPlugin
{
    /// <summary>The plugin id as declared in plugin.json.</summary>
    public const string PluginId = "inecobank";

    /// <summary>
    /// The gateway's getOrderStatusExtended.do errorCode meaning "unregistered orderId":
    /// the session is unknown to the gateway (e.g. it never completed registration or has
    /// expired) and is treated as declined rather than surfaced as an API error.
    /// </summary>
    private const int UnregisteredOrderIdErrorCode = 6;

    /// <summary>
    /// The other code this gateway answers with for an order id it does not know:
    /// <c>{"message":"Wrong order id","code":"9500"}</c>, alongside HTTP 500.
    /// </summary>
    /// <remarks>
    /// The manual documents only <see cref="UnregisteredOrderIdErrorCode"/>, but the live
    /// gateway returns this one, and the difference matters in both directions. A reconciler
    /// asking about a session the bank never registered must read "no such order" and settle,
    /// not raise; and the admin panel's connection probe is built on exactly this response:
    /// reaching it proves the credentials were accepted, since a bad password never gets far
    /// enough to be told the order id is wrong.
    /// </remarks>
    private const int WrongOrderIdErrorCode = 9500;

    /// <summary>The payment page language used when neither the instruction nor the settings name one: Armenian.</summary>
    private const string DefaultLanguage = "hy";

    /// <summary>
    /// The reason logged when the gateway states no currency this plugin offers as a
    /// three-digit numeric code.
    /// </summary>
    private const string CurrencyUnknown = "the deposited currency is missing or unknown";

    /// <summary>The reason logged when the gateway reports no deposited amount above zero.</summary>
    private const string AmountNotPositive = "no deposited amount above zero is reported";

    /// <summary>The prefix of the raw status reported for an <c>orderStatus</c> the gateway returned.</summary>
    private const string RawOrderStatusPrefix = "orderStatus:";

    /// <summary>The prefix of the raw status reported for an <c>errorCode</c> the gateway returned.</summary>
    private const string RawErrorCodePrefix = "errorCode:";

    /// <summary>Structured logger, also passed through to the API client.</summary>
    private readonly ILogger<InecobankPaymentGateway> _logger;

    /// <summary>HTTP client used for all gateway API calls.</summary>
    private readonly HttpClient _http;

    /// <summary>Shared HTTP helper that bounds the calls in time and size and checks the answering host.</summary>
    private readonly PluginHttp _pluginHttp;

    /// <summary>Initializes the gateway; called by the plugin resolver via ActivatorUtilities.</summary>
    /// <param name="configuration">Composed configuration carrying the integration settings.</param>
    /// <param name="logger">Structured logger.</param>
    /// <param name="httpClientFactory">Factory for the outbound HTTP client.</param>
    public InecobankPaymentGateway(
        IConfiguration configuration,
        ILogger<InecobankPaymentGateway> logger,
        IHttpClientFactory httpClientFactory)
        : this(configuration, logger, httpClientFactory.CreateClient(PluginId), TimeProvider.System)
    {
    }

    /// <summary>
    /// Test seam: initializes the gateway with an explicit HTTP client.
    /// Internal on purpose: ActivatorUtilities must only ever see the factory ctor
    /// (an ambient HttpClient is not registered in DI and would fail resolution).
    /// </summary>
    /// <param name="configuration">Composed configuration carrying the integration settings.</param>
    /// <param name="logger">Structured logger.</param>
    /// <param name="httpClient">HTTP client used for gateway calls.</param>
    /// <param name="timeProvider">Clock that runs the deadline of every gateway call.</param>
    internal InecobankPaymentGateway(
        IConfiguration configuration,
        ILogger<InecobankPaymentGateway> logger,
        HttpClient httpClient,
        TimeProvider timeProvider)
        : base(PluginId, configuration, logger)
    {
        _logger = logger;
        _http = httpClient;
        _pluginHttp = new PluginHttp(timeProvider);
    }

    /// <inheritdoc/>
    public string CurrencyCode => InecobankCurrencies.IsSupported(Currency()) ? Currency() : InecobankCurrencies.UnknownNumeric;

    /// <inheritdoc/>
    public async Task<PaymentSession> CreatePaymentAsync(PaymentInstruction instruction, CancellationToken ct)
    {
        var client = CreateClient();
        var currency = RequireCurrency();
        var result = await client.RegisterOrderAsync(
            new InecobankOrderRegistration(
                instruction.OrderNumber,
                instruction.AmountMinor,
                currency,
                instruction.ReturnUrl,
                instruction.Description,
                instruction.Language ?? Language()),
            ct);
        return new PaymentSession(result.OrderId, result.FormUrl);
    }

    /// <inheritdoc/>
    public async Task<GatewayPaymentStatus> GetStatusAsync(string gatewayOrderId, CancellationToken ct)
    {
        var status = await CreateClient().GetOrderStatusAsync(gatewayOrderId, Language(), ct);

        // The session is unknown to the gateway: treat as declined.
        if (status.ErrorCode is UnregisteredOrderIdErrorCode or WrongOrderIdErrorCode)
        {
            return new GatewayPaymentStatus(GatewayPaymentState.Declined, null, $"{RawErrorCodePrefix}{status.ErrorCode}");
        }

        if (status.ErrorCode != 0)
        {
            // The gateway's own text goes to the log only; the exception carries the code.
            _logger.LogWarning(
                "Inecobank {Endpoint} answered error {Code}: {GatewayMessage}",
                InecobankEndpoints.GetOrderStatusExtended,
                status.ErrorCode,
                status.ErrorMessage);
            throw new InecobankApiException(
                status.ErrorCode, $"{InecobankEndpoints.GetOrderStatusExtended}: gateway error {status.ErrorCode}.");
        }

        // errorCode 0 says only "request processed": the payment verdict lives in orderStatus.
        // Refunded and AuthorizationReversed are not reported as Declined. The SDK has no refunded state, and Declined
        // tells the host the old session is dead so a new one may start; for an order whose money was taken and then
        // returned (or whose hold was reversed) that would let a second payment open against it unattended. Pending
        // keeps the host waiting and credits nothing, so an operator settles it. Only an issuer refusal is a decline.
        var raw = $"{RawOrderStatusPrefix}{status.OrderStatus?.ToString(CultureInfo.InvariantCulture) ?? "none"}";
        return (InecobankOrderStatusCode?)status.OrderStatus switch
        {
            InecobankOrderStatusCode.Deposited => MapPaidStatus(status, raw, gatewayOrderId),
            InecobankOrderStatusCode.AuthorizationDeclined => new GatewayPaymentStatus(GatewayPaymentState.Declined, null, raw),
            _ => new GatewayPaymentStatus(GatewayPaymentState.Pending, null, raw),
        };
    }

    /// <inheritdoc/>
    public Task<string> RefundAsync(string gatewayOrderId, long amountMinor, CancellationToken ct) =>
        RefundOnceAsync(gatewayOrderId, amountMinor, alreadyRefundedMinor: 0, refundId: null, ct);

    /// <summary>
    /// Refunds under the host's stable refund id. <c>refund.do</c> takes no idempotency key, so a repeat of a call
    /// whose answer was lost would refund twice. The order status is read first, and the refund counts as already
    /// done when the total the bank reports as refunded is at least
    /// <see cref="RefundInstruction.AlreadyRefundedMinor"/> plus <see cref="RefundInstruction.AmountMinor"/>: the
    /// host records what earlier refunds moved, so a second, smaller partial refund is told apart from a retry.
    /// Otherwise the refund is sent. A status that cannot be read throws and nothing is refunded.
    /// </summary>
    /// <param name="instruction">The order, the amount in minor units, the stable refund id and what was refunded before.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The gateway order id, which is the only reference <c>refund.do</c> gives; the same on a repeat.</returns>
    public Task<string> RefundAsync(RefundInstruction instruction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instruction);
        ArgumentOutOfRangeException.ThrowIfNegative(instruction.AlreadyRefundedMinor);
        return RefundOnceAsync(
            instruction.GatewayOrderId, instruction.AmountMinor, instruction.AlreadyRefundedMinor, instruction.RefundId, ct);
    }

    /// <inheritdoc/>
    public async Task<PaymentCancelResult> CancelPaymentAsync(string gatewayOrderId, CancellationToken ct)
    {
        var client = CreateClient();
        var status = await client.GetOrderStatusAsync(gatewayOrderId, Language(), ct);

        // An order the bank does not know has nothing to void; any other error leaves the state unknown, so it throws.
        if (status.ErrorCode is UnregisteredOrderIdErrorCode or WrongOrderIdErrorCode)
        {
            return new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null);
        }

        if (status.ErrorCode != 0)
        {
            throw new InecobankApiException(
                status.ErrorCode, $"{InecobankEndpoints.GetOrderStatusExtended}: gateway error {status.ErrorCode}.");
        }

        switch ((InecobankOrderStatusCode?)status.OrderStatus)
        {
            case InecobankOrderStatusCode.AuthorizationReversed:
                return new PaymentCancelResult(PaymentCancelOutcome.AlreadyCancelled, gatewayOrderId);
            case InecobankOrderStatusCode.Registered:
            case InecobankOrderStatusCode.PreAuthorized:
            case InecobankOrderStatusCode.AcsAuthenticationInitiated:
                break;
            default:
                // Deposited and refunded money is returned by a refund, and a declined order holds nothing.
                return new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null);
        }

        try
        {
            await client.ReverseAsync(gatewayOrderId, ct);
            return new PaymentCancelResult(PaymentCancelOutcome.Cancelled, gatewayOrderId);
        }
        catch (InecobankApiException ex) when (ex.ErrorCode > 0)
        {
            // The bank refused. The order may have been reversed or settled since the status read, so ask once more
            // rather than guess: only a transport failure (negative code) leaves the outcome unknown and propagates.
            var after = await client.GetOrderStatusAsync(gatewayOrderId, Language(), ct);
            return (InecobankOrderStatusCode?)after.OrderStatus == InecobankOrderStatusCode.AuthorizationReversed
                ? new PaymentCancelResult(PaymentCancelOutcome.AlreadyCancelled, gatewayOrderId)
                : new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null);
        }
    }

    /// <summary>
    /// Reads the order status and refunds only when the bank's refunded total is below
    /// <paramref name="alreadyRefundedMinor"/> plus <paramref name="amountMinor"/>.
    /// </summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="amountMinor">Refund amount in minor units.</param>
    /// <param name="alreadyRefundedMinor">What the host recorded as refunded before this refund; zero on the overload that has none.</param>
    /// <param name="refundId">The host's refund id, for the log; null on the overload that has none.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The gateway order id.</returns>
    /// <exception cref="OverflowException">
    /// The earlier refunds plus the amount do not fit a <see cref="long"/>; nothing is sent.
    /// </exception>
    /// <exception cref="InecobankApiException">
    /// The status or the refund call was refused or failed, or the refunded total is present but not a whole number.
    /// </exception>
    private async Task<string> RefundOnceAsync(string gatewayOrderId, long amountMinor, long alreadyRefundedMinor, string? refundId, CancellationToken ct)
    {
        var client = CreateClient();
        var status = await client.GetOrderStatusAsync(gatewayOrderId, Language(), ct);
        if (status.ErrorCode != 0)
        {
            _logger.LogWarning(
                "Inecobank {Endpoint} answered error {Code} before a refund: {GatewayMessage}",
                InecobankEndpoints.GetOrderStatusExtended,
                status.ErrorCode,
                status.ErrorMessage);
            throw new InecobankApiException(
                status.ErrorCode, $"{InecobankEndpoints.GetOrderStatusExtended}: gateway error {status.ErrorCode}.");
        }

        // An absent total may mean nothing was refunded, but one that is present and unreadable cannot be compared
        // with the refund: it might have landed already, so nothing is sent.
        if (status.RefundedAmountUnreadable)
        {
            throw new InecobankApiException(
                InecobankApiException.TransportFailure,
                $"{InecobankEndpoints.GetOrderStatusExtended}: the refunded total is not a whole number.");
        }

        // A fully refunded order may report only orderStatus 4 and no paymentAmountInfo: then the whole order amount is back.
        var refunded = status.RefundedAmount
            ?? ((InecobankOrderStatusCode?)status.OrderStatus == InecobankOrderStatusCode.Refunded ? status.Amount : null)
            ?? 0;
        // The bank reports a total, not a per-refund record: reaching the earlier total plus this amount means this refund landed.
        if (refunded >= checked(alreadyRefundedMinor + amountMinor))
        {
            _logger.LogInformation(
                "Inecobank refund {RefundId} for gateway order {GatewayOrderId} skipped: {RefundedMinor} refunded covers {AlreadyRefundedMinor} before plus {AmountMinor}",
                refundId,
                gatewayOrderId,
                refunded,
                alreadyRefundedMinor,
                amountMinor);
            return gatewayOrderId;
        }

        // refund.do returns only errorCode: the gateway order id is the only usable reference.
        await client.RefundAsync(gatewayOrderId, amountMinor, ct);
        return gatewayOrderId;
    }

    /// <summary>
    /// Maps a deposited order to paid, but only when the gateway states what it captured: a deposited amount above zero
    /// (<c>paymentAmountInfo.depositedAmount</c>, never the registered order amount) and a currency this plugin
    /// offers. The host skips its amount and currency check for a value that is missing, so a gap here would settle
    /// an invoice for any sum. Anything less is pending with a warning, which credits nothing and keeps the payment
    /// open for an operator.
    /// </summary>
    /// <param name="status">The order status of a deposited order.</param>
    /// <param name="raw">The raw status text to report.</param>
    /// <param name="gatewayOrderId">
    /// The gateway order id the host asked about; the transaction id when the bank gives no reference.
    /// </param>
    /// <returns>The paid status, or a pending one when something the host must check is missing.</returns>
    private GatewayPaymentStatus MapPaidStatus(InecobankOrderStatus status, string raw, string gatewayOrderId)
    {
        if (!InecobankCurrencies.IsSupported(status.Currency))
        {
            return Hold(raw, gatewayOrderId, CurrencyUnknown);
        }

        if (status.DepositedAmount is not > 0)
        {
            return Hold(raw, gatewayOrderId, AmountNotPositive);
        }

        return new GatewayPaymentStatus(
            GatewayPaymentState.Paid,
            status.AuthRefNum ?? gatewayOrderId,
            raw,
            status.DepositedAmount,
            status.Currency);
    }

    /// <summary>Answers pending for a deposited order that cannot be reported as paid, and logs why.</summary>
    /// <param name="raw">The raw status text to report.</param>
    /// <param name="gatewayOrderId">The gateway order id the host asked about.</param>
    /// <param name="reason">The fixed reason, never text taken from the gateway's answer.</param>
    /// <returns>The pending status.</returns>
    private GatewayPaymentStatus Hold(string raw, string gatewayOrderId, string reason)
    {
        _logger.LogWarning(
            "Inecobank order {GatewayOrderId} is deposited but is held as pending: {Reason}", gatewayOrderId, reason);
        return new GatewayPaymentStatus(GatewayPaymentState.Pending, null, raw);
    }

    /// <summary>Builds a fresh low-level API client from the plugin's current integration settings.</summary>
    /// <returns>The configured API client.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a required setting (gateway_url, username, password) is missing.
    /// </exception>
    private IInecobankApi CreateClient()
    {
        var baseUrl = Require(InecobankConfigKeys.GatewayUrl);
        var userName = Require(InecobankConfigKeys.Username);
        var password = Require(InecobankConfigKeys.Password);

        // The merchant password is posted to this address, so anything but an https origin without credentials is
        // refused before a request exists. The address itself is left out of the message: a pasted URL can carry a
        // credential, and the message ends up in logs.
        if (!InecobankGatewayUrl.TryParse(baseUrl, out _))
        {
            throw new InvalidOperationException(
                "The Inecobank gateway URL must be an absolute https address without a user name or password.");
        }

        // The setting is the origin only; the client appends /payment/rest/<endpoint> itself. An
        // admin copying an endpoint URL out of the merchant manual is the easy mistake here, and
        // left alone it produces a doubled path and a bare "request to the gateway failed" that
        // says nothing about which of the five fields is wrong. Naming it costs one comparison.
        if (baseUrl.Contains(InecobankEndpoints.BasePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The Inecobank gateway URL must be the base address only (e.g. https://pg.inecoecom.am), " +
                $"without '{InecobankEndpoints.BasePath}'.");
        }

        return new InecobankApiClient(
            _http, _pluginHttp, new InecobankClientOptions(baseUrl.Trim(), userName, password), _logger);
    }

    /// <summary>Gets the configured ISO 4217 numeric currency code, defaulting to AMD.</summary>
    /// <returns>The numeric currency code as saved, which may be one the plugin does not offer.</returns>
    private string Currency() => GetConfig(InecobankConfigKeys.Currency)?.Trim() is { Length: > 0 } c ? c : InecobankCurrencies.DefaultNumeric;

    /// <summary>Reads the configured currency and refuses one the plugin does not offer.</summary>
    /// <returns>The numeric currency code.</returns>
    /// <exception cref="InvalidOperationException">The saved currency is not one the plugin offers.</exception>
    private string RequireCurrency()
    {
        var currency = Currency();
        return InecobankCurrencies.IsSupported(currency)
            ? currency
            : throw new InvalidOperationException($"Inecobank currency '{currency}' is not one this plugin offers.");
    }

    /// <summary>Gets the configured ISO 639-1 payment page language, defaulting to Armenian.</summary>
    /// <returns>The language code.</returns>
    private string Language() => GetConfig(InecobankConfigKeys.Language) is { Length: > 0 } l ? l : DefaultLanguage;

    /// <summary>Reads a required integration setting, throwing when it is not configured.</summary>
    /// <param name="key">The setting key.</param>
    /// <returns>The setting's value.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the setting is missing.</exception>
    private string Require(string key) =>
        GetConfig(key) ?? throw new InvalidOperationException($"Inecobank: '{key}' setting is required.");
}
