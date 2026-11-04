namespace Innovayse.Hostpanel.Plugins.Inecobank.Domain;

/// <summary>Successful register.do response.</summary>
/// <param name="OrderId">Gateway-side order id.</param>
/// <param name="FormUrl">Hosted payment page URL.</param>
internal sealed record InecobankRegisterResult(string OrderId, string FormUrl);
