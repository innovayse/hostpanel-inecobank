namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain;

/// <summary>Parsed getOrderStatusExtended.do response.</summary>
/// <param name="ErrorCode">Gateway errorCode (0 = request processed; does NOT mean paid).</param>
/// <param name="OrderStatus">Gateway orderStatus (2 = deposited); null when absent.</param>
/// <param name="ErrorMessage">Gateway errorMessage when present.</param>
/// <param name="AuthRefNum">Bank reference number when present (used as the transaction id).</param>
/// <param name="Amount">
/// The registered order amount in minor units when present; what was asked for, not what was taken.
/// </param>
/// <param name="Currency">ISO 4217 numeric currency code of the order when present.</param>
/// <param name="DepositedAmount">
/// The amount the bank says it captured, in minor units (<c>paymentAmountInfo.depositedAmount</c>); null when the
/// gateway does not report it. A paid status is built from this and never from the registered
/// <paramref name="Amount"/>.
/// </param>
/// <param name="RefundedAmount">
/// Total already refunded for the order in minor units (<c>paymentAmountInfo.refundedAmount</c>); null when the
/// gateway does not report it.
/// </param>
/// <param name="RefundedAmountUnreadable">
/// True when <c>paymentAmountInfo.refundedAmount</c> is present but is not a whole number of minor units, as opposed to
/// absent (which can mean nothing was refunded). A refund is never decided on an unreadable total.
/// </param>
internal sealed record InecobankOrderStatus(
    int ErrorCode,
    int? OrderStatus,
    string? ErrorMessage,
    string? AuthRefNum,
    long? Amount,
    string? Currency,
    long? DepositedAmount = null,
    long? RefundedAmount = null,
    bool RefundedAmountUnreadable = false);
