using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Hostpanel.Sdk.Plugins.Enums;
using Hostpanel.Sdk.Plugins.Manifest;
using Hostpanel.Sdk.Plugins.Payment;
using Innovayse.Hostpanel.Plugins.Inecobank.Application;
using Innovayse.Hostpanel.Plugins.Inecobank.Domain;
using Innovayse.Hostpanel.Plugins.Inecobank.Infrastructure.Configuration;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests;

/// <summary>
/// Tests for <c>plugin.json</c>, read the way the host reads it: the SDK's <see cref="PluginManifest"/> with
/// case-insensitive names and camel case enum names. They pin what an installation that already uses the gateway
/// relies on: the module id and the setting keys its stored settings and invoices refer to.
/// </summary>
public sealed partial class PluginManifestTests
{
    /// <summary>The JSON options the host deserialises manifests with.</summary>
    private static readonly JsonSerializerOptions HostJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The locales every manifest text must exist in.</summary>
    private static readonly string[] RequiredLocales = ["en", "ru", "hy"];

    /// <summary>Matches a text key: dot separated words with no spaces, such as <c>setting.gatewayUrl</c>.</summary>
    /// <returns>The compiled pattern.</returns>
    [GeneratedRegex(@"\A[a-zA-Z][a-zA-Z0-9]*(\.[a-zA-Z][a-zA-Z0-9]*)+\z")]
    private static partial Regex TextKeyPattern();

    /// <summary>Reads the manifest that ships with the plugin.</summary>
    /// <returns>The parsed manifest.</returns>
    private static PluginManifest ReadManifest()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "plugin.json"));
        return JsonSerializer.Deserialize<PluginManifest>(json, HostJsonOptions)!;
    }

    /// <summary>The module id, the type and the manifest version are the ones the installation was built on.</summary>
    [Fact]
    public void Manifest_IsAVersion2PaymentPluginWithTheOriginalModuleId()
    {
        var manifest = ReadManifest();

        manifest.ManifestVersion.Should().Be(2);
        manifest.Id.Should().Be("inecobank", "stored settings, invoices and ledger rows refer to this id");
        manifest.Id.Should().Be(InecobankPaymentGateway.PluginId);
        manifest.Type.Should().Be(PluginType.Payment);
        manifest.SdkVersion.Should().Be("1.0", "the host accepts exactly this manifest level today");
        manifest.Capabilities.Should().BeEmpty();
    }

    /// <summary>The manifest version is the assembly version, so a release cannot ship one without the other.</summary>
    [Fact]
    public void Manifest_VersionEqualsTheAssemblyVersion()
    {
        var manifest = ReadManifest();
        var assemblyVersion = typeof(InecobankPaymentGateway).Assembly.GetName().Version!;

        manifest.Version.Should().Be($"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}");
    }

    /// <summary>The entry point names a public type of the plugin assembly that implements the payment contract.</summary>
    [Fact]
    public void Manifest_EntryPointIsAPaymentPluginInThePluginAssembly()
    {
        var manifest = ReadManifest();

        var entry = typeof(InecobankPaymentGateway).Assembly.GetType(manifest.EntryPoint, throwOnError: false);

        entry.Should().NotBeNull();
        entry!.IsPublic.Should().BeTrue();
        typeof(IPaymentPlugin).IsAssignableFrom(entry).Should().BeTrue();
    }

    /// <summary>The setting keys are exactly the ones the built-in provider stored, so no saved value is orphaned.</summary>
    [Fact]
    public void Settings_KeepTheStoredKeys()
    {
        var keys = ReadManifest().GetSettings().Select(setting => setting.Key);

        keys.Should().Equal(
            InecobankConfigKeys.GatewayUrl,
            InecobankConfigKeys.Username,
            InecobankConfigKeys.Password,
            InecobankConfigKeys.Currency,
            InecobankConfigKeys.Language);
    }

    /// <summary>The manifest declares its settings typed, not through the legacy field list.</summary>
    [Fact]
    public void Settings_AreDeclaredTypedAndNotAsLegacyFields()
    {
        var manifest = ReadManifest();

        manifest.Settings.Should().HaveCount(5);
        manifest.Fields.Should().BeEmpty();
    }

    /// <summary>The password is the one secret, so the host encrypts it and never returns it in clear.</summary>
    [Fact]
    public void Settings_OnlyThePasswordIsASecret()
    {
        var secrets = ReadManifest().GetSettings()
            .Where(setting => setting.Type == PluginSettingType.Secret)
            .Select(setting => setting.Key);

        secrets.Should().Equal(InecobankConfigKeys.Password);
    }

    /// <summary>The address is a url and the connection settings are required, as before.</summary>
    [Fact]
    public void Settings_HaveTheOriginalTypesAndRequiredFlags()
    {
        var settings = ReadManifest().GetSettings().ToDictionary(setting => setting.Key);

        settings[InecobankConfigKeys.GatewayUrl].Type.Should().Be(PluginSettingType.Url);
        settings[InecobankConfigKeys.Username].Type.Should().Be(PluginSettingType.Text);
        settings[InecobankConfigKeys.Currency].Type.Should().Be(PluginSettingType.Select);
        settings[InecobankConfigKeys.Language].Type.Should().Be(PluginSettingType.Select);
        settings.Values.Where(setting => setting.Required).Select(setting => setting.Key).Should().Equal(
            InecobankConfigKeys.GatewayUrl, InecobankConfigKeys.Username, InecobankConfigKeys.Password);
    }

    /// <summary>The currency choices are exactly the numeric codes the code accepts, and the default is among them.</summary>
    [Fact]
    public void Manifest_CurrencyOptionsMatchTheSupportedCodes()
    {
        var currency = ReadManifest().GetSettings().Single(setting => setting.Key == InecobankConfigKeys.Currency);

        currency.Options.Select(option => option.Value).Should().Equal(InecobankCurrencies.AllNumeric);
        currency.Default.Should().Be(InecobankCurrencies.DefaultNumeric);
    }

    /// <summary>The credential settings carry a help text, so an administrator is told what to enter.</summary>
    [Fact]
    public void Manifest_CredentialSettingsHaveDescriptions()
    {
        var settings = ReadManifest().GetSettings().ToDictionary(setting => setting.Key);

        settings[InecobankConfigKeys.Username].Description.Should().NotBeNullOrWhiteSpace();
        settings[InecobankConfigKeys.Password].Description.Should().NotBeNullOrWhiteSpace();
    }

    /// <summary>English, Russian and Armenian define the same keys.</summary>
    [Fact]
    public void Locales_DefineTheSameKeysInEveryLanguage()
    {
        var locales = ReadManifest().Locales;

        locales.Keys.Should().BeEquivalentTo(RequiredLocales);
        foreach (var locale in RequiredLocales)
        {
            locales[locale].Keys.Should().BeEquivalentTo(locales["en"].Keys, $"{locale} must mirror en");
            locales[locale].Values.Should().OnlyContain(text => !string.IsNullOrWhiteSpace(text));
        }
    }

    /// <summary>Every label and description that is written as a key exists in the English locale.</summary>
    [Fact]
    public void Settings_TextKeysExistInTheEnglishLocale()
    {
        var manifest = ReadManifest();
        var english = manifest.Locales["en"];

        foreach (var setting in manifest.GetSettings())
        {
            foreach (var text in new[] { setting.Label, setting.Description })
            {
                if (text is not null && TextKeyPattern().IsMatch(text))
                {
                    english.Should().ContainKey(text);
                }
            }
        }
    }

    /// <summary>Every external origin is an https origin with no path, so the host can allow the redirect to it.</summary>
    [Fact]
    public void ExternalOrigins_AreHttpsOriginsWithoutAPath()
    {
        var origins = ReadManifest().ExternalOrigins;

        origins.Should().NotBeEmpty();
        foreach (var origin in origins)
        {
            Uri.TryCreate(origin, UriKind.Absolute, out var uri).Should().BeTrue();
            uri!.Scheme.Should().Be(Uri.UriSchemeHttps);
            origin.Should().Be(uri.GetLeftPart(UriPartial.Authority), "an origin carries no path or trailing slash");
        }
    }

    /// <summary>The settings keys read in code are the ones the manifest declares, and only those.</summary>
    [Fact]
    public void ConfigKeys_AreExactlyTheManifestKeys()
    {
        var codeKeys = typeof(InecobankConfigKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (string)field.GetRawConstantValue()!);

        codeKeys.Should().BeEquivalentTo(ReadManifest().GetSettings().Select(setting => setting.Key));
    }

    /// <summary>
    /// The manifest names an icon inside the package, a hex colour for the fallback block, and the icon file ships
    /// and is a plain SVG: an <c>svg</c> root, no script, no event handler and no reference outside the document.
    /// </summary>
    [Fact]
    public void Manifest_IconIsAPlainSvgInsideThePackage()
    {
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "plugin.json")));
        var icon = manifest.RootElement.GetProperty("icon").GetString();

        icon.Should().Be("assets/icon.svg");
        manifest.RootElement.GetProperty("color").GetString().Should().MatchRegex("^#[0-9a-fA-F]{6}$");

        var path = Path.Combine(AppContext.BaseDirectory, icon!);
        File.Exists(path).Should().BeTrue("The icon named by plugin.json must ship beside the manifest.");

        // XDocument.Load refuses a DTD by default, so an entity cannot pull in anything external.
        var root = System.Xml.Linq.XDocument.Load(path).Root!;
        root.Name.LocalName.Should().Be("svg");
        root.Name.NamespaceName.Should().Be("http://www.w3.org/2000/svg");

        var forbidden = new[] { "script", "foreignObject", "iframe", "object", "embed", "image", "a", "animate", "set" };
        foreach (var element in root.DescendantsAndSelf())
        {
            forbidden.Should().NotContain(element.Name.LocalName);

            foreach (var attribute in element.Attributes())
            {
                attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase).Should().BeFalse($"Event handler {attribute.Name.LocalName} is not allowed.");

                if (attribute.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))
                {
                    attribute.Value.Should().StartWith("#");
                }

                if (attribute.Name.LocalName != "xmlns" && attribute.Name.NamespaceName != "http://www.w3.org/2000/xmlns/")
                {
                    attribute.Value.ToLowerInvariant().Should().NotContain("javascript:");
                    attribute.Value.ToLowerInvariant().Should().NotContain("http:");
                    attribute.Value.ToLowerInvariant().Should().NotContain("https:");
                    attribute.Value.ToLowerInvariant().Should().NotContain("data:");
                }
            }
        }
    }
}
