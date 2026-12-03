using System.Globalization;
using System.Text.Json;
using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Http;
using Innovayse.Hostpanel.Plugins.Inecobank.Application.Interfaces;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Exceptions;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Json;
using Microsoft.Extensions.Logging;
using Polly;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure;

/// <summary>
/// Low-level HTTP client for the Inecobank (Armenian Card) merchant REST API.
/// Sends form-urlencoded POSTs and parses the JSON responses leniently: the
/// gateway returns errorCode sometimes as a number and sometimes as a string.
/// </summary>
internal sealed class InecobankApiClient : IInecobankApi
{
    /// <summary>
    /// Maximum length, in characters, the gateway accepts for the order description field.
    /// Longer descriptions are truncated rather than rejected.
    /// </summary>
    private const int MaxDescriptionLength = 99;

    /// <summary>The largest response read, in bytes; the gateway's answers are small JSON objects.</summary>
    private const int MaxResponseBytes = 1024 * 1024;

    /// <summary>The deadline for one call, from sending the request to the last byte of the answer.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Characters the gateway's request encoding cannot carry and must be stripped from descriptions.</summary>
    private static readonly char[] ForbiddenDescriptionChars = ['%', '+', '\r', '\n'];

    /// <summary>HTTP client used for all requests to the gateway REST API.</summary>
    private readonly HttpClient _http;

    /// <summary>Sends the calls under a deadline, reads the answers bounded and checks where they came from.</summary>
    private readonly PluginHttp _pluginHttp;

    /// <summary>Gateway base URL and merchant credentials.</summary>
    private readonly InecobankClientOptions _options;

    /// <summary>Structured logger; credentials are never logged.</summary>
    private readonly ILogger _logger;

    /// <summary>Initializes the client.</summary>
    /// <param name="http">HTTP client used for all requests.</param>
    /// <param name="pluginHttp">Sends the calls under a deadline and reads the answers bounded.</param>
    /// <param name="options">Gateway URL and merchant credentials.</param>
    /// <param name="logger">Structured logger; credentials are never logged.</param>
    public InecobankApiClient(
        HttpClient http, PluginHttp pluginHttp, InecobankClientOptions options, ILogger logger)
    {
        _http = http;
        _pluginHttp = pluginHttp;
        _options = options;
        _logger = logger;
    }

    /// <summary>Registers an order (one-stage payment) and returns the redirect session.</summary>
    /// <param name="registration">The registration parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The gateway order id and payment form URL.</returns>
    /// <exception cref="InecobankApiException">Thrown on a non-zero errorCode or a malformed response.</exception>
    public async Task<InecobankRegisterResult> RegisterOrderAsync(
        InecobankOrderRegistration registration, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>
        {
            [InecobankFields.UserName] = _options.UserName,
            [InecobankFields.Password] = _options.Password,
            [InecobankFields.OrderNumber] = registration.OrderNumber,
            [InecobankFields.Amount] = registration.AmountMinor.ToString(CultureInfo.InvariantCulture),
            [InecobankFields.Currency] = registration.Currency,
            [InecobankFields.ReturnUrl] = registration.ReturnUrl,
            [InecobankFields.FailUrl] = registration.ReturnUrl,
            [InecobankFields.SessionTimeoutSecs] = registration.SessionTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
        };

        var description = SanitizeDescription(registration.Description);
        if (!string.IsNullOrEmpty(description))
        {
            fields[InecobankFields.Description] = description;
        }

        if (!string.IsNullOrEmpty(registration.Language))
        {
            fields[InecobankFields.Language] = registration.Language;
        }

        using var doc = await PostAsync(InecobankEndpoints.Register, fields, ct);
        ThrowOnError(doc, InecobankEndpoints.Register);

        var orderId = InecobankJson.GetString(doc.RootElement, InecobankFields.OrderId);
        var formUrl = InecobankJson.GetString(doc.RootElement, InecobankFields.FormUrl);
        if (orderId is null || formUrl is null)
        {
            throw new InecobankApiException(
                InecobankFailureKind.Transport, $"{InecobankEndpoints.Register}: the answer carried no order id or payment page address.");
        }

        // The payer is redirected to this address, so a bank answer (or a tampered one) that points anywhere but the
        // configured gateway is refused here instead of sending the payer to a foreign page.
        if (!InecobankGatewayUrl.TryParse(_options.BaseUrl, out var gateway) || !InecobankGatewayUrl.IsOnGateway(gateway, formUrl))
        {
            throw new InecobankApiException(
                InecobankFailureKind.Transport,
                $"{InecobankEndpoints.Register}: the payment page address is not on the configured gateway.");
        }

        _logger.LogInformation(
            "Inecobank order registered: merchant orderNumber {OrderNumber} -> gateway order {GatewayOrderId}",
            registration.OrderNumber, orderId);
        return new InecobankRegisterResult(orderId, formUrl);
    }

    /// <summary>Fetches the extended status of a gateway order.</summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="language">Optional ISO 639-1 language for error messages.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The parsed status; never throws on business error codes: callers map them.</returns>
    public async Task<InecobankOrderStatus> GetOrderStatusAsync(
        string gatewayOrderId, string? language, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>
        {
            [InecobankFields.UserName] = _options.UserName,
            [InecobankFields.Password] = _options.Password,
            [InecobankFields.OrderId] = gatewayOrderId,
        };
        if (!string.IsNullOrEmpty(language))
        {
            fields[InecobankFields.Language] = language;
        }

        using var doc = await PostAsync(InecobankEndpoints.GetOrderStatusExtended, fields, ct);
        var root = doc.RootElement;
        return new InecobankOrderStatus(
            ErrorCode: InecobankJson.GetErrorCode(root),
            OrderStatus: InecobankJson.GetInt(root, InecobankFields.OrderStatus),
            AuthRefNum: InecobankJson.GetString(root, InecobankFields.AuthRefNum),
            Amount: InecobankJson.GetLong(root, InecobankFields.Amount),
            Currency: InecobankJson.GetText(root, InecobankFields.Currency),
            DepositedAmount: InecobankJson.GetPaymentAmount(root, InecobankFields.DepositedAmount),
            RefundedAmount: InecobankJson.GetPaymentAmount(root, InecobankFields.RefundedAmount),
            RefundedAmountUnreadable: InecobankJson.IsPaymentAmountUnreadable(root, InecobankFields.RefundedAmount));
    }

    /// <summary>Refunds a deposited order, fully or partially.</summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="amountMinor">Refund amount in minor units.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="InecobankApiException">Thrown on a non-zero errorCode.</exception>
    public async Task RefundAsync(string gatewayOrderId, long amountMinor, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>
        {
            [InecobankFields.UserName] = _options.UserName,
            [InecobankFields.Password] = _options.Password,
            [InecobankFields.OrderId] = gatewayOrderId,
            [InecobankFields.Amount] = amountMinor.ToString(CultureInfo.InvariantCulture),
        };

        using var doc = await PostAsync(InecobankEndpoints.Refund, fields, ct);
        ThrowOnError(doc, InecobankEndpoints.Refund);
        _logger.LogInformation(
            "Inecobank refund accepted for gateway order {GatewayOrderId}, amount {AmountMinor}",
            gatewayOrderId, amountMinor);
    }

    /// <summary>Reverses (voids) an order that has not been deposited.</summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="InecobankApiException">Thrown on a non-zero errorCode, for example when the order can no longer be reversed.</exception>
    public async Task ReverseAsync(string gatewayOrderId, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>
        {
            [InecobankFields.UserName] = _options.UserName,
            [InecobankFields.Password] = _options.Password,
            [InecobankFields.OrderId] = gatewayOrderId,
        };

        using var doc = await PostAsync(InecobankEndpoints.Reverse, fields, ct);
        ThrowOnError(doc, InecobankEndpoints.Reverse);
        _logger.LogInformation("Inecobank reverse accepted for gateway order {GatewayOrderId}", gatewayOrderId);
    }

    /// <summary>Removes characters the gateway forbids and truncates to <see cref="MaxDescriptionLength"/> chars.</summary>
    /// <param name="description">The raw description, possibly null.</param>
    /// <returns>The sanitized description, or null.</returns>
    internal static string? SanitizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var cleaned = string.Concat(description.Where(c => !ForbiddenDescriptionChars.Contains(c)));
        return cleaned.Length <= MaxDescriptionLength ? cleaned : cleaned[..MaxDescriptionLength];
    }

    /// <summary>Maps a failure of the shared HTTP helper to the plugin's own exception, in one place.</summary>
    /// <param name="endpoint">The gateway endpoint name, included in the message for context.</param>
    /// <param name="fault">The helper's exception.</param>
    /// <returns>The exception to throw.</returns>
    private InecobankApiException ToApiException(string endpoint, PluginHttpException fault)
    {
        if (fault.Fault == PluginHttpFault.UnexpectedHost)
        {
            _logger.LogWarning(
                "Inecobank {Endpoint} was answered from another address; the answer is refused", endpoint);
        }

        var message = fault.Fault switch
        {
            PluginHttpFault.UnexpectedHost =>
                $"{endpoint}: the answer came from another address than the request, which is refused for a call "
                + "that carries credentials.",
            PluginHttpFault.TooLarge => $"{endpoint}: the gateway response was larger than the limit.",
            PluginHttpFault.TimedOut => $"{endpoint}: the request to the gateway timed out.",
            PluginHttpFault.Transport => $"{endpoint}: request to the gateway failed.",
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault.Fault, "Unknown HTTP fault."),
        };
        return new InecobankApiException(InecobankFailureKind.Transport, message, innerException: fault);
    }

    /// <summary>Posts form-urlencoded fields to a gateway endpoint and parses the JSON response.</summary>
    /// <param name="endpoint">The gateway endpoint name (e.g. "register.do").</param>
    /// <param name="fields">The form fields to send.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The parsed JSON response document. Caller owns disposal.</returns>
    /// <exception cref="InecobankApiException">
    /// Thrown with <see cref="InecobankFailureKind.Transport"/> when the request fails outright, times out, is
    /// rejected by the resilience pipeline (timeout or open circuit), the response is too large or comes from
    /// another address, or the response body is not valid JSON: wrapping the original exception as
    /// <see cref="Exception.InnerException"/> so callers only ever need to catch this one type. A
    /// cancellation the caller requested through <paramref name="ct"/> is the one exception that
    /// still propagates unchanged.
    /// </exception>
    private async Task<JsonDocument> PostAsync(
        string endpoint, Dictionary<string, string> fields, CancellationToken ct)
    {
        var url = new Uri($"{_options.BaseUrl.TrimEnd('/')}{InecobankEndpoints.BasePath}/{endpoint}");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields),
        };

        try
        {
            using var response = await _pluginHttp.SendAsync(_http, request, RequestTimeout, ct);
            PluginHttp.EnsureFinalHost(response, url);
            var bytes = await _pluginHttp.ReadBoundedAsync(response, MaxResponseBytes, RequestTimeout, ct);

            // Deliberately no EnsureSuccessStatusCode(). This gateway reports ordinary business
            // outcomes with a 500 and a JSON body that names the problem: asking it for an
            // order id it has never seen answers `500 {"message":"Wrong order id","code":"9500"}`.
            // Treating the status as the verdict threw that body away and turned a perfectly
            // well-understood answer into an opaque transport failure, which is what made the
            // admin panel's connection test report failure for credentials that were correct.
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                throw new InecobankApiException(
                    InecobankFailureKind.Unauthorized,
                    $"{endpoint}: the gateway rejected the merchant credentials.");
            }

            try
            {
                var document = JsonDocument.Parse(bytes);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    // Every reader below calls TryGetProperty, which throws on anything but an object.
                    document.Dispose();
                    throw new InecobankApiException(
                        InecobankFailureKind.Transport,
                        $"{endpoint}: gateway response was not a JSON object (HTTP {(int)response.StatusCode}).");
                }

                return document;
            }
            catch (JsonException ex)
            {
                // Only now is the status worth reporting: the body explained nothing, so the
                // status code is the only thing left to tell an operator what went wrong.
                throw new InecobankApiException(
                    InecobankFailureKind.Transport,
                    $"{endpoint}: gateway response was not valid JSON (HTTP {(int)response.StatusCode}).",
                    innerException: ex);
            }
        }
        catch (PluginHttpException ex)
        {
            throw ToApiException(endpoint, ex);
        }
        catch (ExecutionRejectedException ex)
        {
            // The resilience pipeline in front of the client gave up: its timeout elapsed, or its
            // circuit is open after repeated failures. Neither says anything about the order.
            throw new InecobankApiException(
                InecobankFailureKind.Transport,
                $"{endpoint}: the gateway call was rejected (timeout or open circuit).",
                innerException: ex);
        }
    }

    /// <summary>Throws <see cref="InecobankApiException"/> when the answer's error code is not success.</summary>
    /// <param name="doc">The parsed gateway answer.</param>
    /// <param name="endpoint">The endpoint name, included in the exception message for context.</param>
    /// <exception cref="InecobankApiException">
    /// The answer names an error code other than success. Its message names the endpoint and the code only; the
    /// gateway's own text is neither logged nor put in the exception.
    /// </exception>
    private void ThrowOnError(JsonDocument doc, string endpoint)
    {
        var code = InecobankJson.GetErrorCode(doc.RootElement);
        if (code != (int)InecobankErrorCode.Success)
        {
            _logger.LogWarning("Inecobank {Endpoint} answered error {Code}", endpoint, code);
            throw new InecobankApiException(
                InecobankFailureKind.Gateway, $"{endpoint}: gateway error {code}.", code);
        }
    }
}
