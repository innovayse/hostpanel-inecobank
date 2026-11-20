namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;

/// <summary>
/// The gateway error codes the plugin interprets. The gateway has more; any other value is a refusal the plugin reports
/// by its number and does not interpret.
/// </summary>
public enum InecobankErrorCode
{
    /// <summary>The request was processed. It does not mean the order is paid: the payment verdict lives in the order status.</summary>
    Success = 0,

    /// <summary>
    /// <c>getOrderStatusExtended.do</c> answers this for an order id the gateway does not know ("unregistered orderId"):
    /// the session never completed registration or has expired.
    /// </summary>
    UnregisteredOrderId = 6,

    /// <summary>
    /// The other code this gateway answers with for an order id it does not know,
    /// <c>{"message":"Wrong order id","code":"9500"}</c> alongside HTTP 500. The manual documents only
    /// <see cref="UnregisteredOrderId"/>, but the live gateway returns this one, and reaching it proves the credentials
    /// were accepted, because a bad password never gets far enough to be told the order id is wrong.
    /// </summary>
    WrongOrderId = 9500,
}
