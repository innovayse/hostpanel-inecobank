namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain;

/// <summary>Input for <c>IInecobankApi.RegisterOrderAsync</c>.</summary>
/// <param name="OrderNumber">Merchant order number, unique per attempt, at most 25 characters.</param>
/// <param name="AmountMinor">Amount in minor currency units (luma).</param>
/// <param name="Currency">ISO 4217 numeric currency code: always sent explicitly (gateway defaults to 643/RUB).</param>
/// <param name="ReturnUrl">Absolute URL the payer is redirected back to; also sent as the fail address, so a failed or abandoned attempt lands on the same page and the host reads the verdict from the status.</param>
/// <param name="Description">Optional description; sanitized to the gateway's rules before sending.</param>
/// <param name="Language">Optional ISO 639-1 payment page language.</param>
/// <param name="SessionTimeoutSeconds">How long the payment page stays open, in seconds; the order expires after it.</param>
internal sealed record InecobankOrderRegistration(
    string OrderNumber, long AmountMinor, string Currency,
    string ReturnUrl, string? Description, string? Language, int SessionTimeoutSeconds)
{
    /// <summary>
    /// The payment page lifetime the plugin asks for: 30 minutes. The gateway's own default is 20 minutes, which is short
    /// for a payer who has to fetch a card or finish a 3-D Secure step; a longer one leaves an unpaid order open for
    /// no good reason. The gateway takes whole seconds, 1 to 9 digits.
    /// </summary>
    public const int DefaultSessionTimeoutSeconds = 1800;
}
