using System.Globalization;
using System.Text.Json;
using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Http;
using Innovayse.Hostpanel.Plugins.Inecobank.Application.Interfaces;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;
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

    /// <summary>
    /// Synthetic <see cref="InecobankApiException.ErrorCode"/> used for failures detected on
    /// this side of the HTTP call, a non-2xx response, or a response body that is not valid
    /// JSON, rather than a business error the gateway itself reported. The merchant manual's
    /// errorCode tables are all non-negative (0 = success), so a negative sentinel can never
    /// collide with a real gateway code, no matter which one the bank adds next.
    /// </summary>
    private const int TransportErrorCode = InecobankApiException.TransportFailure;

    /// <summary>
    /// Synthetic <see cref="InecobankApiException.ErrorCode"/> for a gateway that answered
    /// <c>401 Unauthorized</c>. Kept apart from <see cref="TransportErrorCode"/> because the two
    /// need different answers from an operator: a rejected merchant credential is a
    /// configuration mistake to correct, while a transport failure is something to retry.
    /// Verified against the live gateway, which answers <c>401 {"message":"Unauthorized"}</c>
    /// to a wrong password and never uses that status for anything else.
    /// </summary>
    private const int UnauthorizedErrorCode = -2;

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
            ["userName"] = _options.UserName,
            ["password"] = _options.Password,
            ["orderNumber"] = registration.OrderNumber,
            ["amount"] = registration.AmountMinor.ToString(CultureInfo.InvariantCulture),
            ["currency"] = registration.Currency,
            ["returnUrl"] = registration.ReturnUrl,
        };

        var description = SanitizeDescription(registration.Description);
        if (!string.IsNullOrEmpty(description))
        {
            fields["description"] = description;
        }

        if (!string.IsNullOrEmpty(registration.Language))
        {
            fields["language"] = registration.Language;
        }

        using var doc = await PostAsync(InecobankEndpoints.Register, fields, ct);
        ThrowOnError(doc, InecobankEndpoints.Register);

        var orderId = GetString(doc, "orderId");
        var formUrl = GetString(doc, "formUrl");
        if (orderId is null || formUrl is null)
        {
            throw new InecobankApiException(TransportErrorCode, "register.do returned no orderId/formUrl.");
        }

        // The payer is redirected to this address, so a bank answer (or a tampered one) that points anywhere but the
        // configured gateway is refused here instead of sending the payer to a foreign page.
        if (!InecobankGatewayUrl.TryParse(_options.BaseUrl, out var gateway) || !InecobankGatewayUrl.IsOnGateway(gateway, formUrl))
        {
            throw new InecobankApiException(
                TransportErrorCode, "register.do returned a payment page address that is not on the configured gateway.");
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
            ["userName"] = _options.UserName,
            ["password"] = _options.Password,
            ["orderId"] = gatewayOrderId,
        };
        if (!string.IsNullOrEmpty(language))
        {
            fields["language"] = language;
        }

        using var doc = await PostAsync(InecobankEndpoints.GetOrderStatusExtended, fields, ct);
        var root = doc.RootElement;
        return new InecobankOrderStatus(
            ErrorCode: ReadErrorCode(doc),
            OrderStatus: GetLenientInt(root, "orderStatus"),
            ErrorMessage: ReadErrorMessage(doc),
            AuthRefNum: GetString(doc, "authRefNum"),
            Amount: GetLenientLong(root, "amount"),
            Currency: GetLenientString(root, "currency"),
            DepositedAmount: ReadPaymentAmountInfo(root, "depositedAmount"),
            RefundedAmount: ReadPaymentAmountInfo(root, "refundedAmount"),
            RefundedAmountUnreadable: IsPaymentAmountInfoUnreadable(root, "refundedAmount"));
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
            ["userName"] = _options.UserName,
            ["password"] = _options.Password,
            ["orderId"] = gatewayOrderId,
            ["amount"] = amountMinor.ToString(CultureInfo.InvariantCulture),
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
            ["userName"] = _options.UserName,
            ["password"] = _options.Password,
            ["orderId"] = gatewayOrderId,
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
        return new InecobankApiException(TransportErrorCode, message, fault);
    }

    /// <summary>Posts form-urlencoded fields to a gateway endpoint and parses the JSON response.</summary>
    /// <param name="endpoint">The gateway endpoint name (e.g. "register.do").</param>
    /// <param name="fields">The form fields to send.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The parsed JSON response document. Caller owns disposal.</returns>
    /// <exception cref="InecobankApiException">
    /// Thrown with <see cref="TransportErrorCode"/> when the request fails outright, times out, is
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
                    UnauthorizedErrorCode,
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
                        TransportErrorCode,
                        $"{endpoint}: gateway response was not a JSON object (HTTP {(int)response.StatusCode}).");
                }

                return document;
            }
            catch (JsonException ex)
            {
                // Only now is the status worth reporting: the body explained nothing, so the
                // status code is the only thing left to tell an operator what went wrong.
                throw new InecobankApiException(
                    TransportErrorCode,
                    $"{endpoint}: gateway response was not valid JSON (HTTP {(int)response.StatusCode}).",
                    ex);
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
                TransportErrorCode, $"{endpoint}: the gateway call was rejected (timeout or open circuit).", ex);
        }
    }

    /// <summary>Reads one amount of the <c>paymentAmountInfo</c> block the extended status reports.</summary>
    /// <param name="root">The root of the status response.</param>
    /// <param name="member">
    /// The member of the block, for example <c>depositedAmount</c> or <c>refundedAmount</c>.
    /// </param>
    /// <returns>The amount in minor units, or null when the block or the member is absent.</returns>
    private static long? ReadPaymentAmountInfo(JsonElement root, string member) =>
        root.TryGetProperty("paymentAmountInfo", out var info) && info.ValueKind == JsonValueKind.Object
            ? GetLenientLong(info, member)
            : null;

    /// <summary>
    /// Tells whether a member of the <c>paymentAmountInfo</c> block is present with a value that is not a whole
    /// number.
    /// </summary>
    /// <param name="root">The root of the status response.</param>
    /// <param name="member">The member of the block.</param>
    /// <returns>
    /// True when the member is there (and not JSON null) but cannot be read; false when it is absent or readable.
    /// </returns>
    private static bool IsPaymentAmountInfoUnreadable(JsonElement root, string member) =>
        root.TryGetProperty("paymentAmountInfo", out var info)
        && info.ValueKind == JsonValueKind.Object
        && info.TryGetProperty(member, out var value)
        && value.ValueKind != JsonValueKind.Null
        && GetLenientLong(info, member) is null;

    /// <summary>
    /// Reads the error code out of a gateway response, whichever of the two names it used.
    /// </summary>
    /// <remarks>
    /// The merchant manual documents <c>errorCode</c>, and that is what a 200 response carries.
    /// The failure bodies observed from the live gateway carry <c>code</c> instead: e.g.
    /// <c>{"message":"Wrong order id","code":"9500"}</c>. Reading only the documented name left
    /// every such response looking like a success with code 0.
    /// </remarks>
    /// <param name="doc">The parsed gateway response.</param>
    /// <returns>The error code, or 0 when neither field is present.</returns>
    private static int ReadErrorCode(JsonDocument doc)
        => GetLenientInt(doc.RootElement, "errorCode")
           ?? GetLenientInt(doc.RootElement, "code")
           ?? 0;

    /// <summary>
    /// Reads the human-readable error text, whichever of the two names the gateway used.
    /// </summary>
    /// <param name="doc">The parsed gateway response.</param>
    /// <returns>The message, or <see langword="null"/> when neither field is present.</returns>
    private static string? ReadErrorMessage(JsonDocument doc)
        => GetString(doc, "errorMessage") ?? GetString(doc, "message");

    /// <summary>Throws <see cref="InecobankApiException"/> when the response's errorCode is non-zero.</summary>
    /// <param name="doc">The parsed gateway response.</param>
    /// <param name="endpoint">The endpoint name, included in the exception message for context.</param>
    /// <exception cref="InecobankApiException">
    /// Thrown when the response's errorCode is non-zero. Its message names the endpoint and the
    /// code only; the gateway's own text goes to the log, never into the exception.
    /// </exception>
    private void ThrowOnError(JsonDocument doc, string endpoint)
    {
        var code = ReadErrorCode(doc);
        if (code != 0)
        {
            _logger.LogWarning(
                "Inecobank {Endpoint} answered error {Code}: {GatewayMessage}",
                endpoint,
                code,
                ReadErrorMessage(doc));
            throw new InecobankApiException(code, $"{endpoint}: gateway error {code}.");
        }
    }

    /// <summary>Reads a string property from the response root, or null when absent or not a string.</summary>
    /// <param name="doc">The parsed gateway response.</param>
    /// <param name="property">The property name to read.</param>
    /// <returns>The property's string value, or null when absent or of a different JSON kind.</returns>
    private static string? GetString(JsonDocument doc, string property) =>
        doc.RootElement.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    /// <summary>
    /// Reads an integer property that the gateway inconsistently returns as either a JSON
    /// number or a numeric string.
    /// </summary>
    /// <param name="root">The JSON element to read the property from.</param>
    /// <param name="property">The property name to read.</param>
    /// <returns>The parsed integer, or null when absent or not parseable as an integer.</returns>
    private static long? GetLenientLong(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>Reads a property the gateway returns as either a JSON string or a number, as text.</summary>
    /// <param name="root">The JSON element to read the property from.</param>
    /// <param name="property">The property name to read.</param>
    /// <returns>The value as text, or null when absent or neither a string nor a number.</returns>
    private static string? GetLenientString(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var el))
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    /// <summary>Reads a 32-bit integer property the gateway returns as a JSON number or a numeric string.</summary>
    /// <param name="root">The JSON element to read the property from.</param>
    /// <param name="property">The property name to read.</param>
    /// <returns>The parsed integer, or null when absent, not an integer, or outside the 32-bit range.</returns>
    private static int? GetLenientInt(JsonElement root, string property)
    {
        var value = GetLenientLong(root, property);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : null;
    }
}
