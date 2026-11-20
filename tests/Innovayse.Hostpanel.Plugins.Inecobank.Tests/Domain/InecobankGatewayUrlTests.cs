using Innovayse.Hostpanel.Plugins.Inecobank.Domain;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Domain;

/// <summary>Tests for the rules of the gateway address, to which the merchant password is posted.</summary>
public sealed class InecobankGatewayUrlTests
{
    /// <summary>An https origin with a public DNS name is accepted, with or without the trailing slash, and trimmed.</summary>
    /// <param name="text">The saved address.</param>
    [Theory]
    [InlineData("https://pg.inecoecom.am")]
    [InlineData("https://pg.inecoecom.am/")]
    [InlineData("  https://pg.inecoecom.am:8443  ")]
    public void TryParse_AcceptsAnHttpsOriginWithAPublicName(string text)
    {
        InecobankGatewayUrl.TryParse(text, out var origin).Should().BeTrue();

        origin.Should().NotBeNull();
        origin!.Scheme.Should().Be(Uri.UriSchemeHttps);
    }

    /// <summary>Plain http, a missing scheme, credentials, an IP address, localhost, a single label, a path, a query and a fragment are refused.</summary>
    /// <param name="text">The saved address.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://pg.inecoecom.am")]
    [InlineData("pg.inecoecom.am")]
    [InlineData("https://user:pw@pg.inecoecom.am")]
    [InlineData("https://127.0.0.1")]
    [InlineData("https://10.0.0.5:8443")]
    [InlineData("https://[::1]")]
    [InlineData("https://localhost")]
    [InlineData("https://app.localhost")]
    [InlineData("https://internalhost")]
    [InlineData("https://pg.inecoecom.am/payment/rest")]
    [InlineData("https://pg.inecoecom.am/?a=b")]
    [InlineData("https://pg.inecoecom.am/#x")]
    public void TryParse_RefusesAnythingButAPublicHttpsOrigin(string? text)
    {
        InecobankGatewayUrl.TryParse(text, out var origin).Should().BeFalse();

        origin.Should().BeNull();
    }

    /// <summary>A payment page is on the gateway only when scheme, host and port all match and it carries no credentials.</summary>
    /// <param name="formUrl">The address the bank returned.</param>
    /// <param name="expected">Whether it is on the gateway.</param>
    [Theory]
    [InlineData("https://pg.inecoecom.am/pay?mdOrder=1", true)]
    [InlineData("https://PG.inecoecom.am/pay", true)]
    [InlineData("http://pg.inecoecom.am/pay", false)]
    [InlineData("https://pg.inecoecom.am:8443/pay", false)]
    [InlineData("https://pg.inecoecom.am.evil.example/pay", false)]
    [InlineData("https://user:pw@pg.inecoecom.am/pay", false)]
    [InlineData("/pay", false)]
    public void IsOnGateway_ComparesSchemeHostAndPort(string formUrl, bool expected)
    {
        var gateway = new Uri("https://pg.inecoecom.am");

        InecobankGatewayUrl.IsOnGateway(gateway, formUrl).Should().Be(expected);
    }
}
