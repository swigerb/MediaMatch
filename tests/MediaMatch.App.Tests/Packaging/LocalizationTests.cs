using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Services;

namespace MediaMatch.App.Tests.Packaging;

public sealed class LocalizationTests
{
    private static readonly string App = FindApp();
    private static readonly string Strings = Path.Combine(App, "Strings");
    private static readonly Regex Token = new(@"\{[^{}]+\}");

    [Fact]
    public void Resources_AllShippedLanguages_PreserveKeysAndFormatting()
    {
        var languages = Directory.GetFiles(Strings, "*.resw", SearchOption.AllDirectories)
            .Select(file => Path.GetFileName(Path.GetDirectoryName(file))!).ToArray();
        languages.Should().BeEquivalentTo("en-US", "de-DE", "es-ES", "fr-FR", "ja-JP");
        var english = Load("en-US");
        foreach (var language in languages)
        {
            var resources = Load(language);
            resources.Keys.Should().BeEquivalentTo(english.Keys, language);
            foreach (var (key, value) in resources)
            {
                var context = $"{language}: {key}";
                value.Should().NotBeNullOrWhiteSpace(context);
                var tokens = Token.Matches(english[key]).Select(match => match.Value).ToArray();
                Token.Matches(value).Select(match => match.Value).Should().BeEquivalentTo(tokens, context);
                if (tokens.Any(token => char.IsDigit(token[1])))
                    CompositeFormat.Parse(value);
            }
            if (language == "en-US")
                continue;
            foreach (var key in new[] { "MainWindowHomeNavigationItem.Content", "ExplorerTitle",
                         "AppDescription", "HomeMatchAllPlural", "ReviewClearHistoryPrompt", "ConfigLoadFailed" })
                resources[key].Should().NotBe(english[key], $"{language}: {key}");
        }
    }

    [Fact]
    public void FrenchRevert_UsesTheSameDistinctVerbOnTheToolbarAndConfirmation()
    {
        var french = Load("fr-FR");
        french["HomePageRevertBatchButton.Content"].Should().Be("Rétablir le lot").And.Be(french["HomeRevertBatch"]);
        french["HistoryPageRevertSessionButton.Label"].Should().Be("Rétablir la session").And.Be(french["ReviewRevertSession"]);
        french["HomeCancel"].Should().Be("Annuler");
        french["ReviewCancel"].Should().Be("Annuler");
    }

    [Fact]
    public void Resources_FixMatchButton_AccessibleNameContainsItsVisibleLabel()
    {
        foreach (var language in new[] { "en-US", "de-DE", "es-ES", "fr-FR", "ja-JP" })
        {
            var resources = Load(language);
            var label = resources["HomePageFixMatchText.Text"].TrimEnd('…');
            resources["ReviewMatchFileById"].Should().Contain(label,
                $"{language}: voice control users say the label they see");
        }
    }

    [Fact]
    public void Resources_XamlOverrides_MatchRealPropertiesAndEnglishDefaults()
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var elements = AppFiles("*.xaml")
            .SelectMany(path => XDocument.Load(path).Root!.DescendantsAndSelf())
            .Where(element => element.Attribute(xaml + "Uid") != null)
            .ToDictionary(element => element.Attribute(xaml + "Uid")!.Value, StringComparer.OrdinalIgnoreCase);
        var english = Load("en-US");
        var groups = english.Where(pair => pair.Key.Contains('.')).GroupBy(pair => pair.Key.Split('.')[0]).ToList();
        groups.Select(group => group.Key).Should().BeEquivalentTo(elements.Keys);
        foreach (var group in groups)
        {
            group.Key.Should().MatchRegex("^[A-Za-z][A-Za-z0-9_]*$");
            english.Should().NotContainKey(group.Key, "an MRT subtree cannot also be a string");
            foreach (var (key, value) in group)
            {
                var property = key[(group.Key.Length + 1)..]
                    .Replace("[using:Microsoft.UI.Xaml.Automation]AutomationProperties.", "AutomationProperties.")
                    .Replace("[using:Microsoft.UI.Xaml.Controls]ToolTipService.", "ToolTipService.");
                if (property.Contains('.'))
                    key.Should().StartWith(group.Key + ".[using:", "attached properties need a qualified name");
                ((string?)elements[group.Key].Attribute(property)).Should().Be(value, key);
            }
        }
    }

    [Fact]
    public void Resources_ApplicationLookups_ResolveInTheCatalog()
    {
        var resources = Load("en-US");
        var code = AppFiles("*.cs").Concat(Directory.GetFiles(
            Path.Combine(App, "..", "Shared", "Uno"), "*Console*.cs"));
        foreach (var path in code)
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(path),
                         @"(?:UiText\.(?:Get|Format)|\bText)\(\s*""(\w+)"""))
            {
                resources.Should().ContainKey(match.Groups[1].Value, Path.GetFileName(path));
            }
        }
    }

    [Fact]
    public void Resources_SafeNamingFields_LocalizeEveryFieldTheServiceCanName()
    {
        var english = Load("en-US");
        foreach (var field in SafeNamingAdjustment.FieldNames)
        {
            // Key parity above carries each English key into every shipped language.
            english.Should().ContainKey(ExpressionEditorViewModel.AdjustedFieldKey(field))
                .WhoseValue.Should().Be(field);
            var note = SafeNamingAdjustment.Format(field, "AC/DC", "AC-DC");
            ExpressionEditorViewModel.LocalizeDiagnostic(note).Should().Be(note, "English matches the CLI");
        }
    }

    private static Dictionary<string, string> Load(string language) =>
        XDocument.Load(Path.Combine(Strings, language, "Resources.resw")).Root!.Elements("data")
            .ToDictionary(item => item.Attribute("name")!.Value, item => item.Element("value")!.Value,
                StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> AppFiles(string pattern) =>
        new[] { "", "Controls", "Dialogs", "Pages", "Services", "ViewModels" }
            .SelectMany(folder => Directory.GetFiles(Path.Combine(App, folder), pattern));

    private static string FindApp()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MediaMatch.slnx")))
                return Path.Combine(dir.FullName, "src", "MediaMatch.App");
        throw new DirectoryNotFoundException("Could not locate MediaMatch.slnx.");
    }
}
