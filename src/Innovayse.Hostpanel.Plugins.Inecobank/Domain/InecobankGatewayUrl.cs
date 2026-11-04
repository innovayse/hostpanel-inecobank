using System.Diagnostics.CodeAnalysis;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain;

/// <summary>
/// The rules for the gateway address: the merchant password is posted to it, so it must be an https origin with
/// no credentials in it, and the payment page the bank answers with must be on the same host.
/// </summary>
internal static class InecobankGatewayUrl
{
    /// <summary>Reads the configured gateway address.</summary>
    /// <param name="text">The saved setting.</param>
    /// <param name="origin">The parsed address when the result is <see langword="true"/>; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the text is an absolute https address with no user information.</returns>
    public static bool TryParse(string? text, [NotNullWhen(true)] out Uri? origin)
    {
        origin = null;
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps
            || parsed.UserInfo.Length > 0
            || string.IsNullOrEmpty(parsed.Host))
        {
            return false;
        }

        origin = parsed;
        return true;
    }

    /// <summary>Tells whether the payment page address the bank returned is on the configured gateway.</summary>
    /// <param name="gateway">The configured gateway address.</param>
    /// <param name="formUrl">The address the bank returned for the payment page.</param>
    /// <returns><see langword="true"/> when it is an https address, with no user information, on the gateway's host and port.</returns>
    public static bool IsOnGateway(Uri gateway, string formUrl)
    {
        return Uri.TryCreate(formUrl, UriKind.Absolute, out var page)
            && page.Scheme == Uri.UriSchemeHttps
            && page.UserInfo.Length == 0
            && string.Equals(page.Host, gateway.Host, StringComparison.OrdinalIgnoreCase)
            && page.Port == gateway.Port;
    }
}
