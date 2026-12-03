namespace Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Json;

/// <summary>The names of the form fields the gateway takes and the JSON members it answers with.</summary>
internal static class InecobankFields
{
    /// <summary>Request: the merchant API user name.</summary>
    public const string UserName = "userName";

    /// <summary>Request: the merchant API password.</summary>
    public const string Password = "password";

    /// <summary>Request: the merchant order number.</summary>
    public const string OrderNumber = "orderNumber";

    /// <summary>Request and answer: the gateway's order id.</summary>
    public const string OrderId = "orderId";

    /// <summary>Request and answer: the amount in minor units.</summary>
    public const string Amount = "amount";

    /// <summary>Request and answer: the ISO 4217 numeric currency.</summary>
    public const string Currency = "currency";

    /// <summary>Request: the address the payer returns to.</summary>
    public const string ReturnUrl = "returnUrl";

    /// <summary>Request: the address the payer lands on when the payment fails.</summary>
    public const string FailUrl = "failUrl";

    /// <summary>Request: seconds the payment page stays open before the order expires.</summary>
    public const string SessionTimeoutSecs = "sessionTimeoutSecs";

    /// <summary>Request: the order description.</summary>
    public const string Description = "description";

    /// <summary>Request: the payment page language.</summary>
    public const string Language = "language";

    /// <summary>Answer: the payment page address.</summary>
    public const string FormUrl = "formUrl";

    /// <summary>Answer: the order status.</summary>
    public const string OrderStatus = "orderStatus";

    /// <summary>Answer: the authorization reference.</summary>
    public const string AuthRefNum = "authRefNum";

    /// <summary>Answer: the block holding the captured and refunded amounts.</summary>
    public const string PaymentAmountInfo = "paymentAmountInfo";

    /// <summary>Answer, inside the amount block: the captured amount.</summary>
    public const string DepositedAmount = "depositedAmount";

    /// <summary>Answer, inside the amount block: the total refunded.</summary>
    public const string RefundedAmount = "refundedAmount";

    /// <summary>Answer: the documented name of the error code.</summary>
    public const string ErrorCode = "errorCode";

    /// <summary>Answer: the name the live gateway uses for the error code in its failure bodies, such as <c>{"message":"Wrong order id","code":"9500"}</c>.</summary>
    public const string Code = "code";
}
