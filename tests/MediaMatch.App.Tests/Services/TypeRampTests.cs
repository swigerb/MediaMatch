using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Tests.Services;

public sealed class TypeRampTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData(FontScale.Small, 12, 10, 24, 12)]
    [InlineData(FontScale.Medium, 14, 12, 28, 14)]
    [InlineData(FontScale.Large, 16, 14, 32, 16)]
    [InlineData(FontScale.ExtraLarge, 18, 15, 36, 18)]
    public void Sizes_FontScale_ResizesTextAndIconsWithTheBaseSize(
        FontScale scale, double body, double caption, double title, double icon)
    {
        var sizes = TypeRamp.Sizes(scale);

        sizes.Keys.Should().BeEquivalentTo(TypeRamp.Keys);
        TypeRamp.BaseSize(scale).Should().Be(body);
        sizes["ControlContentThemeFontSize"].Should().Be(body);
        sizes["BodyTextBlockFontSize"].Should().Be(body);
        sizes["CaptionTextBlockFontSize"].Should().Be(caption);
        sizes["TitleTextBlockFontSize"].Should().Be(title);
        sizes["MediaMatchIconFontSize"].Should().Be(icon);
    }

    [Fact]
    public void AppXaml_TypeScaleDictionary_HoldsTheMediumSizes()
    {
        // App.xaml holds the Medium sizes for anything created before TypeRampResources applies the
        // saved setting, so they must match TypeRamp.
        var dictionary = AppResources().Element(Presentation("ResourceDictionary.MergedDictionaries"))!
            .Elements(Presentation("ResourceDictionary"))
            .Single(element => element.Elements(Xaml + "Double").Any(size =>
                (string?)size.Attribute(Xaml + "Key") == TypeRamp.MarkerKey));

        var sizes = dictionary.Elements(Xaml + "Double").ToDictionary(
            size => (string)size.Attribute(Xaml + "Key")!,
            size => double.Parse(size.Value, System.Globalization.CultureInfo.InvariantCulture));

        sizes.Should().Equal(TypeRamp.Sizes(FontScale.Medium));
    }

    [Theory]
    [InlineData("CaptionTextBlockStyle")]
    [InlineData("BodyTextBlockStyle")]
    [InlineData("BodyStrongTextBlockStyle")]
    [InlineData("BodyLargeTextBlockStyle")]
    [InlineData("SubtitleTextBlockStyle")]
    [InlineData("TitleTextBlockStyle")]
    [InlineData("TitleLargeTextBlockStyle")]
    [InlineData("DisplayTextBlockStyle")]
    public void AppXaml_TextStyle_ReadsItsSizeThroughThemeResource(string style)
    {
        // The Windows versions of these styles read their size once, so text already on screen
        // would keep the old size when the setting changes.
        var setter = AppResources().Elements(Presentation("Style"))
            .Single(element => (string?)element.Attribute(Xaml + "Key") == style)
            .Elements(Presentation("Setter"))
            .Single(element => (string?)element.Attribute("Property") == "FontSize");

        ((string?)setter.Attribute("Value")).Should().Be(
            $"{{ThemeResource {style.Replace("Style", "FontSize", StringComparison.Ordinal)}}}");
    }

    [Fact]
    public void WindowsAppXaml_FontSizes_ComeFromTheTypeScale()
    {
        var appDirectory = Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App");
        var resource = new Regex(@"^\{ThemeResource (?<key>\w+)\}$");
        var failures = new List<string>();

        foreach (var file in Directory.GetFiles(appDirectory, "*.xaml", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                                    !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var document = XDocument.Load(file, LoadOptions.SetLineInfo);
            var values = document.Descendants().Attributes()
                .Where(attribute => attribute.Name.LocalName.EndsWith("FontSize", StringComparison.Ordinal))
                .Select(attribute => (Element: attribute.Parent!, Value: attribute.Value))
                .Concat(document.Descendants(Presentation("Setter"))
                    .Where(setter => ((string?)setter.Attribute("Property"))?.EndsWith("FontSize", StringComparison.Ordinal) == true)
                    .Select(setter => (Element: setter, Value: (string?)setter.Attribute("Value") ?? string.Empty)));

            foreach (var (element, value) in values)
            {
                if (value.StartsWith("{x:Bind ", StringComparison.Ordinal))
                    continue;

                var match = resource.Match(value);
                if (!match.Success || !TypeRamp.Keys.Contains(match.Groups["key"].Value))
                {
                    failures.Add($"{Path.GetRelativePath(appDirectory, file)}:" +
                        $"{((System.Xml.IXmlLineInfo)element).LineNumber} FontSize=\"{value}\"");
                }
            }
        }

        failures.Should().BeEmpty(
            "a fixed size, a StaticResource or a size outside the type scale ignores the Font size setting; " +
            "use a text style or a type scale key through ThemeResource (docs/type-scale.md)");
    }

    [Fact]
    public void Write_DictionaryWithOldSizes_ReplacesEverySizeAndKeepsOtherKeys()
    {
        var resources = new Dictionary<object, object> { ["OtherKey"] = "kept" };
        TypeRamp.Write(resources, FontScale.Small);

        TypeRamp.Write(resources, FontScale.ExtraLarge);

        resources.Should().HaveCount(TypeRamp.Keys.Count + 1);
        resources["OtherKey"].Should().Be("kept");
        foreach (var (key, size) in TypeRamp.Sizes(FontScale.ExtraLarge))
            resources[key].Should().Be(size, key);
    }

    [Fact]
    public void LibraryKeys_AreTypeScaleKeys()
    {
        TypeRamp.LibraryKeys.Should().NotBeEmpty().And.BeSubsetOf(TypeRamp.Keys);
    }

    [Fact]
    public void WindowsApp_TypeScaleAttach_OnlyInPageConstructors()
    {
        // Changing an element's resources while it is in the window breaks the Light and Dark themes
        // (docs/type-scale.md), so a scope is only attached while the page is being created.
        var appDirectory = Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App");
        var member = new Regex(@"^\s*(public|internal|private|protected)\b[^=;]*?\b(?<name>\w+)\s*\(");
        var failures = new List<string>();

        foreach (var file in Directory.GetFiles(appDirectory, "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                                    !path.EndsWith("TypeRampResources.cs", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(file);
            var className = Path.GetFileName(file).Split('.')[0];
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("TypeRampResources.AttachTo(", StringComparison.Ordinal))
                    continue;

                var enclosing = lines.Take(i).Reverse().Select(line => member.Match(line)).FirstOrDefault(match => match.Success);
                if (enclosing?.Groups["name"].Value != className)
                    failures.Add($"{Path.GetRelativePath(appDirectory, file)}:{i + 1}");
            }
        }

        failures.Should().BeEmpty("a type scale scope may only be attached in a page's constructor");
    }

    private static XElement AppResources() =>
        XDocument.Load(Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App", "App.xaml"))
            .Root!
            .Element(Presentation("Application.Resources"))!
            .Element(Presentation("ResourceDictionary"))!;

    private static XName Presentation(string name) =>
        XName.Get(name, "http://schemas.microsoft.com/winfx/2006/xaml/presentation");

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the MediaMatch repository root.");
    }
}
