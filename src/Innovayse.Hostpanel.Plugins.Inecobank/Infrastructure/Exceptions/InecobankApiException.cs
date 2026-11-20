using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Exceptions;

/// <summary>
/// Raised for every failure of a gateway call: a refusal by the gateway, a transport problem or rejected credentials.
/// Callers rely on this being the only exception type <c>InecobankApiClient</c> throws, so every failure surfaced to them
/// is wrapped in this type. The message names the endpoint and the code only; the gateway's own text is neither logged
/// nor put in the exception.
/// </summary>
public sealed class InecobankApiException : Exception
{
    /// <summary>Initializes the exception.</summary>
    /// <param name="kind">Why the call failed.</param>
    /// <param name="message">A message naming the endpoint and the failure, with no gateway text.</param>
    /// <param name="gatewayCode">The error code the gateway answered, for a <see cref="InecobankFailureKind.Gateway"/> failure.</param>
    /// <param name="innerException">The original transport or parsing exception, when there is one.</param>
    public InecobankApiException(
        InecobankFailureKind kind, string message, int? gatewayCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        GatewayCode = gatewayCode;
    }

    /// <summary>Gets why the call failed.</summary>
    public InecobankFailureKind Kind { get; }

    /// <summary>Gets the error code the gateway answered (see the merchant manual's error tables), or <see langword="null"/> when it answered none.</summary>
    public int? GatewayCode { get; }
}
