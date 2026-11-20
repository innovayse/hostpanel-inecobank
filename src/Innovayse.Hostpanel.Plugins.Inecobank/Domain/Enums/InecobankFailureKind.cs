namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;

/// <summary>Why a call to the gateway failed, as reported by the API client.</summary>
public enum InecobankFailureKind
{
    /// <summary>The gateway answered and refused the operation with an error code other than success.</summary>
    Gateway = 1,

    /// <summary>
    /// The call failed on this side of the HTTP call: no connection, a timeout, a refused policy, an answer that is too
    /// large, from another address or not a JSON object. Something to retry, and nothing is known about the order.
    /// </summary>
    Transport = 2,

    /// <summary>The gateway rejected the merchant credentials (HTTP 401): a configuration mistake to correct, not to retry.</summary>
    Unauthorized = 3,
}
