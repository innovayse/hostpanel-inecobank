using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests;

/// <summary>
/// What the marketplace shows for the plugin: the tags in <c>plugin.json</c> and the cover image in the
/// <c>screenshots</c> folder that ships in the package. The marketplace refuses a package whose tags or images break its
/// rules, so these tests fail first, in this repository, instead of at publish time.
/// </summary>
public sealed partial class PluginListingTests
{
    /// <summary>The most tags a manifest may list.</summary>
    private const int MaxTags = 10;

    /// <summary>The largest screenshot the marketplace accepts, in bytes (2 MiB).</summary>
    private const int MaxImageBytes = 2 * 1024 * 1024;

    /// <summary>The largest side of a screenshot the marketplace accepts, in pixels.</summary>
    private const int MaxSidePixels = 8000;

    /// <summary>The cover file name.</summary>
    private const string CoverFile = "inecobank-cover.webp";

    /// <summary>A tag: 2 to 30 lowercase letters, digits or hyphens.</summary>
    /// <returns>The pattern.</returns>
    [GeneratedRegex("^[a-z0-9-]{2,30}$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();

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

    /// <summary>Reads the tags of the manifest as written in the repository.</summary>
    /// <returns>The tags, or an empty list when the manifest lists none.</returns>
    private static List<string> ReadTags()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "plugin.json")));
        if (!manifest.RootElement.TryGetProperty("tags", out var tags))
        {
            return [];
        }

        return tags.EnumerateArray().Select(tag => tag.GetString() ?? string.Empty).ToList();
    }

    /// <summary>Reads the pixel size of a WebP image from its header.</summary>
    /// <param name="bytes">The file content.</param>
    /// <returns>The width and height, or <see langword="null"/> when the content is not a lossy or lossless WebP image.</returns>
    private static (int Width, int Height)? ReadWebpSize(byte[] bytes)
    {
        if (bytes.Length < 30 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WEBP")
        {
            return null;
        }

        var chunk = Encoding.ASCII.GetString(bytes, 12, 4);
        if (chunk == "VP8 ")
        {
            return (BitConverter.ToUInt16(bytes, 26) & 0x3FFF, BitConverter.ToUInt16(bytes, 28) & 0x3FFF);
        }

        if (chunk == "VP8L")
        {
            var bits = BitConverter.ToUInt32(bytes, 21);
            return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk == "VP8X")
        {
            return ((bytes[24] | (bytes[25] << 8) | (bytes[26] << 16)) + 1, (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16)) + 1);
        }

        return null;
    }

    /// <summary>The manifest lists one to ten tags, each well formed, none twice.</summary>
    [Fact]
    public void Manifest_ListsWellFormedTags()
    {
        var tags = ReadTags();

        tags.Should().NotBeEmpty().And.HaveCountLessThanOrEqualTo(MaxTags);
        tags.Should().OnlyHaveUniqueItems();
        tags.Should().OnlyContain(tag => TagPattern().IsMatch(tag), "a tag is 2 to 30 lowercase letters, digits or hyphens");
    }

    /// <summary>The cover is a real WebP image inside the marketplace limits, in the folder that ships in the package.</summary>
    [Fact]
    public void Cover_IsARealWebpImageWithinTheMarketplaceLimits()
    {
        var path = Path.Combine(RepositoryRoot(), "screenshots", CoverFile);
        var bytes = File.ReadAllBytes(path);
        var size = ReadWebpSize(bytes);

        bytes.Length.Should().BeInRange(1, MaxImageBytes);
        size.Should().NotBeNull("the cover must be a WebP image");
        size!.Value.Width.Should().BeInRange(1, MaxSidePixels);
        size.Value.Height.Should().BeInRange(1, MaxSidePixels);
    }

    /// <summary>Every image in the screenshots folder is a real WebP inside the marketplace limits, there are at most ten, and each has its editable SVG source in the design folder.</summary>
    [Fact]
    public void Screenshots_AreWithinTheMarketplaceLimitsAndHaveSources()
    {
        const int maxScreenshots = 10;
        var files = Directory.GetFiles(Path.Combine(RepositoryRoot(), "screenshots"), "*.webp");

        files.Should().HaveCountGreaterThan(1).And.HaveCountLessThanOrEqualTo(maxScreenshots);
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            var size = ReadWebpSize(bytes);

            bytes.Length.Should().BeInRange(1, MaxImageBytes, "{0} must stay under the marketplace size limit", file);
            size.Should().NotBeNull("{0} must be a WebP image", file);
            size!.Value.Width.Should().BeInRange(1, MaxSidePixels);
            size.Value.Height.Should().BeInRange(1, MaxSidePixels);
            File.Exists(Path.Combine(RepositoryRoot(), "design", Path.GetFileNameWithoutExtension(file) + ".svg")).Should().BeTrue("{0} needs its SVG source", file);
        }
    }

    /// <summary>The editable source of the cover stays in the repository, so the picture can be changed without redrawing it.</summary>
    [Fact]
    public void Cover_HasItsSvgSource()
    {
        var path = Path.Combine(RepositoryRoot(), "design", "inecobank-cover.svg");

        File.Exists(path).Should().BeTrue();
        File.ReadAllText(path).Should().Contain("<svg");
    }
}
