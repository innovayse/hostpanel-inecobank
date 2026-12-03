using System.Globalization;
using Hostpanel.Sdk.Base;
using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Http;
using Hostpanel.Sdk.Plugins.Payment;
using Innovayse.Hostpanel.Plugins.Inecobank.Application.Interfaces;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Exceptions;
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
    /// <exception cref="ArgumentNullException"><paramref name="instruction"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The return address is not an absolute https address.</exception>
    /// <exception cref="InvalidOperationException">A setting is missing or malformed.</exception>
    /// <exception cref="InecobankApiException">The gateway refused the order or the call failed.</exception>
    public async Task<PaymentSession> CreatePaymentAsync(PaymentInstruction instruction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instruction);

        // Checked before the first call to the gateway: a registered order whose return address is unusable cannot be
        // taken back, and the payer would come back over plain text or not at all.
        if (!InecobankReturnUrl.IsAllowed(instruction.ReturnUrl))
        {
            throw new ArgumentException("The return address must be an absolute https address.", nameof(instruction));
        }

        var client = CreateClient();
        var currency = RequireCurrency();
        var result = await client.RegisterOrderAsync(
            new InecobankOrderRegistration(
                instruction.OrderNumber,
                instruction.AmountMinor,
                currency,
                instruction.ReturnUrl,
                instruction.Description,
                PageLanguage(instruction.Language),
                InecobankOrderRegistration.DefaultSessionTimeoutSeconds),
            ct);
        return new PaymentSession(result.OrderId, result.FormUrl);
    }

    /// <inheritdoc/>
    /// <exception cref="InecobankApiException">The status could not be read, or the gateway refused the question.</exception>
    public async Task<GatewayPaymentStatus> GetStatusAsync(string gatewayOrderId, CancellationToken ct)
    {
        var status = await ReadStatusAsync(CreateClient(), gatewayOrderId, ct);

        // The session is unknown to the gateway: treat as declined.
        if (status.IsUnknownOrder)
        {
            return new GatewayPaymentStatus(GatewayPaymentState.Declined, null, $"{RawErrorCodePrefix}{status.ErrorCode}");
        }

        // errorCode 0 says only "request processed": the payment verdict lives in orderStatus.
        // AuthorizationReversed (the hold was released before any deposit) and Refunded (the deposit was given back) are
        // Declined, as the SDK documents for a cancelled or refunded payment. Reversed is not used: it is for a payment the
        // gateway took back by itself after confirming it, and this gateway's status carries no such signal, so a refund
        // the host asked for is never mistaken for one.
        var raw = $"{RawOrderStatusPrefix}{status.OrderStatus?.ToString(CultureInfo.InvariantCulture) ?? "none"}";
        return (InecobankOrderStatusCode?)status.OrderStatus switch
        {
            InecobankOrderStatusCode.Deposited => MapPaidStatus(status, raw, gatewayOrderId),
            InecobankOrderStatusCode.AuthorizationDeclined => new GatewayPaymentStatus(GatewayPaymentState.Declined, null, raw)
            {
                // The status gives a decline but no portable reason, so the generic one is reported and no gateway text.
                FailureReason = PaymentFailureReason.Declined,
            },
            InecobankOrderStatusCode.AuthorizationReversed or InecobankOrderStatusCode.Refunded =>
                new GatewayPaymentStatus(GatewayPaymentState.Declined, null, raw),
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
    /// <remarks>
    /// The order is read first: only one that is registered, held or in 3-D Secure can be reversed, and a deposited one is
    /// given back by a refund. After a refused reversal the order is read once more to tell one that is already reversed
    /// (<see cref="PaymentCancelOutcome.AlreadyCancelled"/>) from one that can no longer be reversed
    /// (<see cref="PaymentCancelOutcome.NotCancellable"/>), so a repeated cancel never fails. A refusal for an order that
    /// is still open is rethrown, because its cause is not known.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="gatewayOrderId"/> is blank.</exception>
    /// <exception cref="InecobankApiException">
    /// The outcome is unknown: the gateway could not be reached, refused the credentials or the question, or refused the
    /// reversal of an order that is still open.
    /// </exception>
    public async Task<PaymentCancelResult> CancelPaymentAsync(string gatewayOrderId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gatewayOrderId);

        var client = CreateClient();
        var status = await ReadStatusAsync(client, gatewayOrderId, ct);

        // An order the bank does not know has nothing to void.
        if (status.IsUnknownOrder)
        {
            return new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null);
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
        catch (InecobankApiException refusal) when (refusal.Kind == InecobankFailureKind.Gateway)
        {
            // The bank refused. The order may have been reversed or settled since the status read, so ask once more
            // rather than guess; a transport failure or rejected credentials leave the outcome unknown and propagate.
            var after = await ReadStatusAsync(client, gatewayOrderId, ct);
            switch (after.IsUnknownOrder ? null : (InecobankOrderStatusCode?)after.OrderStatus)
            {
                case InecobankOrderStatusCode.AuthorizationReversed:
                    return new PaymentCancelResult(PaymentCancelOutcome.AlreadyCancelled, gatewayOrderId);
                case InecobankOrderStatusCode.Registered:
                case InecobankOrderStatusCode.PreAuthorized:
                case InecobankOrderStatusCode.AcsAuthenticationInitiated:
                    // Still open, yet the bank refused: the cause is not known, so the refusal is reported, not hidden.
                    throw;
                default:
                    // Deposited, refunded, declined or an order the bank no longer knows: nothing left to reverse.
                    return new PaymentCancelResult(PaymentCancelOutcome.NotCancellable, null);
            }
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
        var status = await ReadStatusAsync(client, gatewayOrderId, ct);

        // An order the bank does not know has nothing to give back, and the refund is not sent at it.
        if (status.IsUnknownOrder)
        {
            throw new InecobankApiException(
                InecobankFailureKind.Gateway,
                $"{InecobankEndpoints.GetOrderStatusExtended}: the order is unknown, so there is nothing to refund.",
                status.ErrorCode);
        }

        // An absent total may mean nothing was refunded, but one that is present and unreadable cannot be compared
        // with the refund: it might have landed already, so nothing is sent.
        if (status.RefundedAmountUnreadable)
        {
            throw new InecobankApiException(
                InecobankFailureKind.Transport,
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

        // The merchant password is posted to this address, so anything but an https origin with a public DNS name,
        // without credentials, path, query or fragment, is refused before a request exists. The address itself is left
        // out of the message: a pasted URL can carry a credential, and the message ends up in logs.
        if (!InecobankGatewayUrl.TryParse(baseUrl, out _))
        {
            throw new InvalidOperationException(
                "The Inecobank gateway URL must be an https origin with a public host name, scheme and host only, "
                + "without a path or a user name or password.");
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

    /// <summary>Picks the payment page language: the payer's when the page offers it, else the saved default, else Armenian.</summary>
    /// <param name="payerLanguage">The ISO 639-1 language of the payment instruction, or <see langword="null"/>.</param>
    /// <returns>The language code the gateway takes.</returns>
    private string PageLanguage(string? payerLanguage)
    {
        if (InecobankLanguages.TryParse(payerLanguage, out var language)
            || InecobankLanguages.TryParse(GetConfig(InecobankConfigKeys.Language), out language))
        {
            return InecobankLanguages.ToWire(language);
        }

        return InecobankLanguages.ToWire(InecobankLanguages.Default);
    }

    /// <summary>Reads an order's status and refuses any error code except success and an unknown order.</summary>
    /// <param name="client">The API client.</param>
    /// <param name="gatewayOrderId">The gateway's order id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A status that is either a success or an unknown order; callers check <see cref="InecobankOrderStatus.IsUnknownOrder"/>.</returns>
    /// <exception cref="InecobankApiException">The call failed or the gateway answered any other error code.</exception>
    private async Task<InecobankOrderStatus> ReadStatusAsync(
        IInecobankApi client, string gatewayOrderId, CancellationToken ct)
    {
        var status = await client.GetOrderStatusAsync(gatewayOrderId, PageLanguage(null), ct);
        if (status.IsSuccess || status.IsUnknownOrder)
        {
            return status;
        }

        // The gateway's own text is never read; the code is what an operator looks up.
        _logger.LogWarning(
            "Inecobank {Endpoint} answered error {Code}", InecobankEndpoints.GetOrderStatusExtended, status.ErrorCode);
        throw new InecobankApiException(
            InecobankFailureKind.Gateway,
            $"{InecobankEndpoints.GetOrderStatusExtended}: gateway error {status.ErrorCode}.",
            status.ErrorCode);
    }

    /// <summary>Reads a required integration setting, throwing when it is not configured.</summary>
    /// <param name="key">The setting key.</param>
    /// <returns>The setting's value.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the setting is missing.</exception>
    private string Require(string key) =>
        GetConfig(key) ?? throw new InvalidOperationException($"Inecobank: '{key}' setting is required.");
}
