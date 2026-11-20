namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain;

/// <summary>
/// The rule for the address the gateway sends the payer back to. The gateway redirects the payer's browser to it after
/// the payment page, so an address that is not absolute https would send the payer, and the payment parameters in the
/// query, over plain text or to a place no browser can resolve. It is checked before anything is sent to the gateway.
/// </summary>
internal static class InecobankReturnUrl
{
    /// <summary>Checks that an address is one the gateway may send a payer back to.</summary>
    /// <param name="url">The return address the host passed in the payment instruction.</param>
    /// <returns><see langword="true"/> for an absolute https address with no embedded credentials; otherwise <see langword="false"/>.</returns>
    public static bool IsAllowed(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0;
    }
}
