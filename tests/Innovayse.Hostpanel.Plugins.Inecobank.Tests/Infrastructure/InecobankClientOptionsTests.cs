
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Infrastructure;

/// <summary>Tests for <see cref="InecobankClientOptions"/>.</summary>
public sealed class InecobankClientOptionsTests
{
    /// <summary><c>ToString</c> omits the password.</summary>
    [Fact]
    public void ToString_OmitsThePassword()
    {
        var options = new InecobankClientOptions("https://testpg.example.am", "merchant-api", "secret-pw");

        var text = options.ToString();

        text.Should().Contain("merchant-api").And.NotContain("secret-pw");
    }
}
