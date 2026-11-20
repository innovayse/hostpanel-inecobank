using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain.Enums;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Domain;

/// <summary>Tests for the mapping of a language code to the payment page language.</summary>
public sealed class InecobankLanguagesTests
{
    /// <summary>Each offered language is read whatever its case, and the older Armenian code is Armenian.</summary>
    /// <param name="text">The code.</param>
    /// <param name="expected">The language.</param>
    [Theory]
    [InlineData("hy", InecobankLanguage.Armenian)]
    [InlineData("am", InecobankLanguage.Armenian)]
    [InlineData(" RU ", InecobankLanguage.Russian)]
    [InlineData("en", InecobankLanguage.English)]
    public void TryParse_ReadsAnOfferedLanguage(string text, InecobankLanguage expected)
    {
        InecobankLanguages.TryParse(text, out var language).Should().BeTrue();

        language.Should().Be(expected);
    }

    /// <summary>A blank code and a language the page does not offer are not read.</summary>
    /// <param name="text">The code.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("de")]
    [InlineData("hy-AM")]
    public void TryParse_RefusesWhatThePageDoesNotOffer(string? text)
    {
        InecobankLanguages.TryParse(text, out _).Should().BeFalse();
    }

    /// <summary>Each language is written as its two letter wire code, and an undefined value is refused.</summary>
    [Fact]
    public void ToWire_WritesTheTwoLetterCode()
    {
        InecobankLanguages.ToWire(InecobankLanguage.Armenian).Should().Be("hy");
        InecobankLanguages.ToWire(InecobankLanguage.Russian).Should().Be("ru");
        InecobankLanguages.ToWire(InecobankLanguage.English).Should().Be("en");
        InecobankLanguages.ToWire(InecobankLanguages.Default).Should().Be("hy");
        var undefined = () => InecobankLanguages.ToWire((InecobankLanguage)99);
        undefined.Should().Throw<ArgumentOutOfRangeException>();
    }
}
