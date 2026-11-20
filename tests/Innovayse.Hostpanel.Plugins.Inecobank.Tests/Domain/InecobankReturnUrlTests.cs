using Innovayse.Hostpanel.Plugins.Inecobank.Domain;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Domain;

/// <summary>Tests for the rule of the address the gateway sends the payer back to.</summary>
public sealed class InecobankReturnUrlTests
{
    /// <summary>An absolute https address without credentials is allowed.</summary>
    [Fact]
    public void IsAllowed_AcceptsAnAbsoluteHttpsAddress()
    {
        InecobankReturnUrl.IsAllowed("https://portal.example/payment/result?invoice=7").Should().BeTrue();
    }

    /// <summary>A missing, relative, plain http or credentialed address is refused.</summary>
    /// <param name="url">The return address.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/payment/result")]
    [InlineData("http://portal.example/r")]
    [InlineData("ftp://portal.example/r")]
    [InlineData("https://user:pw@portal.example/r")]
    public void IsAllowed_RefusesAnythingElse(string? url)
    {
        InecobankReturnUrl.IsAllowed(url).Should().BeFalse();
    }
}
