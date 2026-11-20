using System.Text.Json;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests;

/// <summary>
/// Pins the manifest texts: every label, description and option of every setting is a key, and each key has a text in
/// English, Russian and Armenian, so the Integrations page never shows a raw key to an operator.
/// </summary>
public sealed class PluginLocalesTests
{
    /// <summary>The locales the manifest must carry.</summary>
    private static readonly string[] Locales = ["en", "ru", "hy"];

    /// <summary>Reads the manifest copied beside the test assembly.</summary>
    /// <returns>The parsed manifest; the caller disposes it.</returns>
    private static JsonDocument Load()
    {
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "plugin.json")));
    }

    /// <summary>Collects every text key the settings refer to: labels, descriptions and option labels.</summary>
    /// <param name="root">The manifest root.</param>
    /// <returns>The keys.</returns>
    private static HashSet<string> ReferencedKeys(JsonElement root)
    {
        var referenced = new HashSet<string>();
        foreach (var setting in root.GetProperty("settings").EnumerateArray())
        {
            referenced.Add(setting.GetProperty("label").GetString()!);
            if (setting.TryGetProperty("description", out var description))
            {
                referenced.Add(description.GetString()!);
            }

            if (setting.TryGetProperty("options", out var options))
            {
                foreach (var option in options.EnumerateArray())
                {
                    referenced.Add(option.GetProperty("label").GetString()!);
                }
            }
        }

        return referenced;
    }

    /// <summary>Every text key a setting refers to exists in English, Russian and Armenian with a non-blank text.</summary>
    [Fact]
    public void Manifest_EveryTextKeyExistsInEveryLocale()
    {
        using var document = Load();
        var root = document.RootElement;
        var referenced = ReferencedKeys(root);

        foreach (var locale in Locales)
        {
            var texts = root.GetProperty("locales").GetProperty(locale);
            foreach (var key in referenced)
            {
                texts.TryGetProperty(key, out var text).Should().BeTrue($"{locale} must define '{key}'");
                string.IsNullOrWhiteSpace(text.GetString()).Should().BeFalse($"{locale} must give '{key}' a text");
            }
        }
    }

    /// <summary>No locale carries a key that no setting refers to, so a renamed setting cannot leave a stale text behind.</summary>
    [Fact]
    public void Manifest_NoLocaleHoldsAnUnusedKey()
    {
        using var document = Load();
        var root = document.RootElement;
        var referenced = ReferencedKeys(root);

        foreach (var locale in Locales)
        {
            var held = root.GetProperty("locales").GetProperty(locale).EnumerateObject().Select(p => p.Name);
            held.Should().OnlyContain(key => referenced.Contains(key), $"{locale} must not hold a stale key");
        }
    }

    /// <summary>The language setting is a choice of the three payment page languages, with Armenian as the default.</summary>
    [Fact]
    public void Manifest_LanguageIsASelectOfTheOfferedLanguages()
    {
        using var document = Load();
        var language = document.RootElement.GetProperty("settings").EnumerateArray()
            .Single(setting => setting.GetProperty("key").GetString() == "language");

        language.GetProperty("type").GetString().Should().Be("select");
        language.GetProperty("default").GetString().Should().Be("hy");
        language.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("value").GetString())
            .Should().Equal("hy", "ru", "en");
    }
}
