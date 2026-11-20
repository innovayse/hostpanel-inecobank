using System.Globalization;
using System.Text.Json;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Json;

/// <summary>
/// Lenient readers for the gateway's JSON bodies. The same field arrives as a number from one answer and as text from
/// another (<c>errorCode</c>, <c>amount</c> and <c>currency</c> both ways), so every read accepts both.
/// </summary>
internal static class InecobankJson
{
    /// <summary>Reads a member as text, only when the gateway sent a JSON string.</summary>
    /// <param name="root">The object holding the member.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The text, or <see langword="null"/> when absent or of a different JSON kind.</returns>
    public static string? GetString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;
    }

    /// <summary>Reads a member the gateway returns as either a JSON string or a number, as text.</summary>
    /// <param name="root">The object holding the member.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The value as text, or <see langword="null"/> when absent or neither a string nor a number.</returns>
    public static string? GetText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
    }

    /// <summary>Reads a 64-bit integer member the gateway returns as a JSON number or a numeric string.</summary>
    /// <param name="root">The object holding the member.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The integer, or <see langword="null"/> when absent or not an integer.</returns>
    public static long? GetLong(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element))
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(
                element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>Reads a 32-bit integer member the gateway returns as a JSON number or a numeric string.</summary>
    /// <param name="root">The object holding the member.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The integer, or <see langword="null"/> when absent, not an integer, or outside the 32-bit range.</returns>
    public static int? GetInt(JsonElement root, string name)
    {
        var value = GetLong(root, name);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : null;
    }

    /// <summary>Reads one amount of the <c>paymentAmountInfo</c> block the extended status reports.</summary>
    /// <param name="root">The root of the status answer.</param>
    /// <param name="member">The member of the block, for example <c>depositedAmount</c> or <c>refundedAmount</c>.</param>
    /// <returns>The amount in minor units, or <see langword="null"/> when the block or the member is absent.</returns>
    public static long? GetPaymentAmount(JsonElement root, string member)
    {
        return root.TryGetProperty(InecobankFields.PaymentAmountInfo, out var info) && info.ValueKind == JsonValueKind.Object
            ? GetLong(info, member)
            : null;
    }

    /// <summary>Tells whether a member of the <c>paymentAmountInfo</c> block is present with a value that is not a whole number.</summary>
    /// <param name="root">The root of the status answer.</param>
    /// <param name="member">The member of the block.</param>
    /// <returns>
    /// True when the member is there (and not JSON null) but cannot be read; false when it is absent or readable.
    /// </returns>
    public static bool IsPaymentAmountUnreadable(JsonElement root, string member)
    {
        return root.TryGetProperty(InecobankFields.PaymentAmountInfo, out var info)
            && info.ValueKind == JsonValueKind.Object
            && info.TryGetProperty(member, out var value)
            && value.ValueKind != JsonValueKind.Null
            && GetLong(info, member) is null;
    }

    /// <summary>Reads the error code out of an answer, whichever of the two names it used.</summary>
    /// <remarks>
    /// The merchant manual documents <c>errorCode</c>, and that is what a 200 answer carries. The failure bodies observed
    /// from the live gateway carry <c>code</c> instead, for example <c>{"message":"Wrong order id","code":"9500"}</c>.
    /// Reading only the documented name left every such answer looking like a success.
    /// </remarks>
    /// <param name="root">The root of the answer.</param>
    /// <returns>The error code, or 0 when neither member is present.</returns>
    public static int GetErrorCode(JsonElement root)
    {
        return GetInt(root, InecobankFields.ErrorCode) ?? GetInt(root, InecobankFields.Code) ?? 0;
    }
}
