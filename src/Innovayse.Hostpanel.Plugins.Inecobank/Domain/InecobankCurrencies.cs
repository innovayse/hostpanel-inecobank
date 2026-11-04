namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain;

/// <summary>
/// The currencies the plugin offers, as ISO 4217 numeric codes: the form the host speaks, the form the gateway's
/// <c>currency</c> field takes and the form <c>plugin.json</c> lists in the currency setting (a test keeps the two in step).
/// </summary>
/// <remarks>
/// Every currency offered has an ISO 4217 minor unit of two decimals, so the amount in minor units the host sends is
/// already the amount the gateway expects and nothing is converted. A currency with another exponent is not offered
/// until its conversion is written and tested here, because a wrong exponent charges the payer a different amount.
/// </remarks>
internal static class InecobankCurrencies
{
    /// <summary>The numeric code used when the administrator has not chosen one: Armenian dram.</summary>
    public const string DefaultNumeric = "051";

    /// <summary>The numeric code reported while the configured currency is not one this plugin offers; it matches no invoice.</summary>
    public const string UnknownNumeric = "000";

    /// <summary>Gets every numeric code the plugin offers, in the order the setting lists them.</summary>
    public static IReadOnlyList<string> AllNumeric { get; } = [DefaultNumeric, "840", "978", "643"];

    /// <summary>Tells whether the plugin offers a currency.</summary>
    /// <param name="numeric">The three digit ISO 4217 numeric code.</param>
    /// <returns><see langword="true"/> when the plugin offers the currency.</returns>
    public static bool IsSupported(string? numeric)
    {
        return numeric is not null && AllNumeric.Contains(numeric, StringComparer.Ordinal);
    }
}
