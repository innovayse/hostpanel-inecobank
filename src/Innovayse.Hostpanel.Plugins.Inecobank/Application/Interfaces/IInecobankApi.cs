using Innovayse.Hostpanel.Plugins.Inecobank.Domain;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Application.Interfaces;

/// <summary>
/// The port to the Inecobank (Armenian Card) merchant REST API. The gateway use cases depend on this
/// contract only; the HTTP client in Infrastructure implements it.
/// </summary>
internal interface IInecobankApi
{
    /// <summary>Registers an order (one-stage payment) and returns the redirect session.</summary>
    /// <param name="registration">The registration parameters.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The gateway order id and payment form URL.</returns>
    /// <remarks>Throws the plugin's own failure exception on a non-zero errorCode or a malformed answer.</remarks>
    Task<InecobankRegisterResult> RegisterOrderAsync(InecobankOrderRegistration registration, CancellationToken ct);

    /// <summary>Fetches the extended status of a gateway order.</summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="language">Optional ISO 639-1 language for error messages.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The parsed status; business error codes are returned, not thrown.</returns>
    /// <remarks>Throws the plugin's own failure exception when the gateway cannot be reached or answers with something that is not JSON.</remarks>
    Task<InecobankOrderStatus> GetOrderStatusAsync(string gatewayOrderId, string? language, CancellationToken ct);

    /// <summary>Refunds a deposited order, fully or partially.</summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="amountMinor">Refund amount in minor units.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the gateway accepted the refund.</returns>
    /// <remarks>Throws the plugin's own failure exception on a non-zero errorCode.</remarks>
    Task RefundAsync(string gatewayOrderId, long amountMinor, CancellationToken ct);

    /// <summary>Reverses (voids) an order that has not been deposited.</summary>
    /// <param name="gatewayOrderId">The gateway-side order id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the gateway reversed the order.</returns>
    /// <remarks>Throws the plugin's own failure exception on a non-zero errorCode, for example when the order can no longer be reversed.</remarks>
    Task ReverseAsync(string gatewayOrderId, CancellationToken ct);
}
