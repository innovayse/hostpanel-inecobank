using System.Text.Json;
using System.Text.RegularExpressions;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests;

/// <summary>
/// What a release must carry so the marketplace can show it completely: the optional manifest members that state the
/// host range, the permissions, the licence and the documentation and support links, and a <c>CHANGELOG.md</c> section for
/// the version, because the changelog ships inside the signed package and the marketplace takes the release notes of the
/// uploaded version from it. The marketplace refuses a version without notes, so these tests fail first, in this
/// repository, instead of at publish time.
/// </summary>
public sealed class ReleaseMetadataTests
{
    /// <summary>The shortest release notes the marketplace accepts, in characters.</summary>
    private const int MinNotesLength = 10;

    /// <summary>The longest release notes the marketplace accepts, in characters.</summary>
    private const int MaxNotesLength = 10000;

    /// <summary>The permission names a manifest may declare.</summary>
    private static readonly string[] KnownPermissions = ["process", "rawSockets", "reflectionEmit", "nativeInterop", "fileSystem"];

    /// <summary>A strict <c>major.minor.patch</c> version, the only form the host range accepts.</summary>
    private static readonly Regex StrictVersion = new(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);

    /// <summary>The heading of a released version in the changelog, <c>## [x.y.z]</c>, followed by anything.</summary>
    private static readonly Regex VersionHeading = new(@"^## \[(\d+\.\d+\.\d+)\]", RegexOptions.CultureInvariant);

    /// <summary>Finds the repository root: the nearest folder above the test output that holds a solution file.</summary>
    /// <returns>The repository root folder.</returns>
    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && folder.GetFiles("*.sln").Length == 0)
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found above the test output.");
    }

    /// <summary>Reads the manifest as written in the repository.</summary>
    /// <returns>The parsed manifest; the caller disposes it.</returns>
    private static JsonDocument ReadManifest()
    {
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "plugin.json")));
    }

    /// <summary>Reads the lines of the changelog as written in the repository.</summary>
    /// <returns>The lines of <c>CHANGELOG.md</c>.</returns>
    private static string[] ReadChangelogLines()
    {
        return File.ReadAllLines(Path.Combine(RepositoryRoot(), "CHANGELOG.md"));
    }

    /// <summary>Reads a text member of the manifest.</summary>
    /// <param name="manifest">The parsed manifest.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The text, or <see langword="null"/> when the member is missing or is not text.</returns>
    private static string? Text(JsonDocument manifest, string name)
    {
        return manifest.RootElement.TryGetProperty(name, out var member) && member.ValueKind == JsonValueKind.String
            ? member.GetString()
            : null;
    }

    /// <summary>The manifest names a licence that agrees with the LICENSE file of the repository.</summary>
    [Fact]
    public void Manifest_NamesTheLicenceOfTheLicenceFile()
    {
        using var manifest = ReadManifest();
        var licence = File.ReadAllText(Path.Combine(RepositoryRoot(), "LICENSE"));
        var expected = licence.Contains("GNU AFFERO GENERAL PUBLIC LICENSE", StringComparison.Ordinal) ? "AGPL-3.0" : "Proprietary";

        Assert.Equal(expected, Text(manifest, "license"));
    }

    /// <summary>The host range starts at a strict version, and an upper bound, when there is one, is a strict version that is not below it.</summary>
    [Fact]
    public void Manifest_DeclaresAStrictHostVersionRange()
    {
        using var manifest = ReadManifest();
        var minimum = Text(manifest, "minHostVersion");
        var maximum = Text(manifest, "maxHostVersion");

        Assert.NotNull(minimum);
        Assert.Matches(StrictVersion, minimum!);
        if (maximum is not null)
        {
            Assert.Matches(StrictVersion, maximum);
            Assert.True(Version.Parse(maximum) >= Version.Parse(minimum!), "maxHostVersion must not be below minHostVersion.");
        }
    }

    /// <summary>The manifest names the SDK package it is built on and the first host that ships it.</summary>
    [Fact]
    public void Manifest_NamesSdk319AndHost012()
    {
        using var manifest = ReadManifest();

        Assert.Equal("3.19.0", Text(manifest, "sdkPackageVersion"));
        Assert.Equal("0.12.0", Text(manifest, "minHostVersion"));
    }

    /// <summary>The manifest states its permissions: the list is present and holds only names the marketplace knows.</summary>
    [Fact]
    public void Manifest_DeclaresItsPermissions()
    {
        using var manifest = ReadManifest();

        Assert.True(manifest.RootElement.TryGetProperty("permissions", out var permissions), "The manifest must state its permissions, even when it needs none.");
        Assert.Equal(JsonValueKind.Array, permissions.ValueKind);
        foreach (var permission in permissions.EnumerateArray())
        {
            Assert.Contains(permission.GetString() ?? string.Empty, KnownPermissions);
        }
    }

    /// <summary>The documentation link is https and the support link is https or mailto.</summary>
    [Fact]
    public void Manifest_LinksToDocumentationAndSupport()
    {
        using var manifest = ReadManifest();
        var documentation = Text(manifest, "documentationUrl");
        var support = Text(manifest, "supportUrl");

        Assert.NotNull(documentation);
        Assert.StartsWith("https://", documentation!, StringComparison.Ordinal);
        Assert.NotNull(support);
        Assert.True(
            support!.StartsWith("https://", StringComparison.Ordinal) || support.StartsWith("mailto:", StringComparison.Ordinal),
            "supportUrl must be an https address or a mailto address.");
    }

    /// <summary>The changelog has a section for the version being released, long enough for the marketplace to accept it as release notes.</summary>
    [Fact]
    public void Changelog_HasReleaseNotesForTheVersion()
    {
        using var manifest = ReadManifest();
        var lines = ReadChangelogLines();

        // A manifest that keeps a placeholder version (the release workflow fills it from the tag) is checked against the newest section.
        var version = Text(manifest, "version");
        if (version is null or "0.0.0")
        {
            version = lines.Select(line => VersionHeading.Match(line)).First(match => match.Success).Groups[1].Value;
        }

        var heading = "## [" + version + "]";
        var start = Array.FindIndex(lines, line => line.StartsWith(heading, StringComparison.Ordinal));
        Assert.True(start >= 0, "CHANGELOG.md has no section '" + heading + "'.");

        var notes = string.Join('\n', lines.Skip(start + 1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal))).Trim();

        Assert.InRange(notes.Length, MinNotesLength, MaxNotesLength);
    }
}
