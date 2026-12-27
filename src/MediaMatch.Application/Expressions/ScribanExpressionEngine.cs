using System.Text.RegularExpressions;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using Scriban;
using Scriban.Runtime;
using Scriban.Syntax;

namespace MediaMatch.Application.Expressions;

/// <summary>
/// Expression engine using Scriban templates.
/// Supports shorthand expressions like "{n} ({y})/Season {s00}/{n} - {s00e00} - {t}"
/// which are auto-converted to Scriban syntax "{{n}} ({{y}})/Season {{s00}}/{{n}} - {{s00e00}} - {{t}}".
/// </summary>
public partial class ScribanExpressionEngine : IExpressionEngine
{
    internal const string OptionalTokenSentinel = "\uE000";

    private static readonly IReadOnlyDictionary<string, object> SupportedBindingValues =
        BuildSupportedBindingValues();

    // Matches single-brace variable references like {n}, {s00e00}, {mm.clean_filename t}
    // but NOT double-brace (already Scriban) or content that looks like literal JSON/code.
    [GeneratedRegex(@"(?<!\{)\{([a-zA-Z_][\w.]*(?:\s[^}]*)?)\}(?!\})", RegexOptions.Compiled)]
    private static partial Regex FileBotVarPattern();

    [GeneratedRegex(@"\{\{\s*([a-zA-Z_][\w.]*)\s*\}\}", RegexOptions.Compiled)]
    private static partial Regex ScribanVarPattern();

    [GeneratedRegex(@"\(\s*\uE000\s*\)", RegexOptions.Compiled)]
    private static partial Regex OptionalParenthesesPattern();

    [GeneratedRegex(@"\[\s*\uE000\s*\]", RegexOptions.Compiled)]
    private static partial Regex OptionalSquareBracketsPattern();

    [GeneratedRegex(@"\{\s*\uE000\s*\}", RegexOptions.Compiled)]
    private static partial Regex OptionalBracesPattern();

    // [tmdbid-{tmdbid}] and similar labelled tags mean nothing without their value.
    [GeneratedRegex(@"[\[(][A-Za-z]+\s*[-=:]\s*\uE000\s*[\])]", RegexOptions.Compiled)]
    private static partial Regex OptionalLabelledTagPattern();

    [GeneratedRegex(@"\s*-\s*\uE000", RegexOptions.Compiled)]
    private static partial Regex OptionalAfterHyphenPattern();

    [GeneratedRegex(@"\uE000\s*-\s*", RegexOptions.Compiled)]
    private static partial Regex OptionalBeforeHyphenPattern();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex RepeatedWhitespacePattern();

    /// <inheritdoc />
    public string Evaluate(string expression, IMediaBindings bindings)
    {
        if (!TryValidateBraceStructure(expression, out _))
            return string.Empty;

        var scribanExpr = ConvertFromFileBotSyntax(expression);
        var template = Template.Parse(scribanExpr);

        if (template.HasErrors)
            return string.Empty;

        var context = BuildContext(bindings);
        return CleanOptionalTokenArtifacts(template.Render(context));
    }

    /// <inheritdoc />
    public bool Validate(string expression, out string? error)
    {
        if (!TryValidateBraceStructure(expression, out error))
            return false;

        var scribanExpr = ConvertFromFileBotSyntax(expression);
        var template = Template.Parse(scribanExpr);

        if (template.HasErrors)
        {
            error = string.Join(
                "; ",
                template.Messages.Select(
                    message => ExpressionValidationFormatter.Format(message.Message)));
            return false;
        }

        try
        {
            template.Render(BuildValidationContext());
            error = null;
            return true;
        }
        catch (ScriptRuntimeException ex)
        {
            error = ExpressionValidationFormatter.Format(ex.Message);
            return false;
        }
    }

    /// <inheritdoc />
    public bool Validate(
        string expression,
        IMediaBindings bindings,
        out string? error)
    {
        if (!Validate(expression, out error))
            return false;

        var shorthandTokens = FileBotVarPattern()
            .Matches(expression)
            .Select(match => match.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1])
            .Where(token => token.All(character => character is '_' or '.' ||
                char.IsLetterOrDigit(character)) &&
                token.Any(character => character is '_' or '.' || char.IsLetter(character)))
            .Where(token => !token.StartsWith("mm.", StringComparison.Ordinal));
        var scribanTokens = ScribanVarPattern()
            .Matches(expression)
            .Select(match => match.Groups[1].Value)
            .Where(token => !token.StartsWith("mm.", StringComparison.Ordinal));
        var missing = shorthandTokens
            .Concat(scribanTokens)
            .Where(token =>
                !bindings.HasBinding(token) ||
                IsRequiredToken(token) &&
                IsMissingValue(token, bindings.GetValue(token)))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (missing.Count > 0)
        {
            error = $"Unknown or unavailable token(s): {string.Join(", ", missing)}.";
            return false;
        }

        try
        {
            var template = Template.Parse(ConvertFromFileBotSyntax(expression));
            template.Render(BuildContext(
                bindings,
                strictVariables: true,
                omitMissingValues: true));
            error = null;
            return true;
        }
        catch (ScriptRuntimeException ex)
        {
            error = ExpressionValidationFormatter.Format(ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Convert shorthand {var} expressions to Scriban {{var}} syntax.
    /// Only converts single-brace patterns that look like variable references.
    /// Already-doubled braces are left untouched.
    /// </summary>
    public static string ConvertFromFileBotSyntax(string fileBotExpression) =>
        FileBotVarPattern().Replace(fileBotExpression, "{{$1}}");

    private static bool TryValidateBraceStructure(string expression, out string? error)
    {
        for (var index = 0; index < expression.Length; index++)
        {
            if (expression[index] == '{')
            {
                var delimiterLength = index + 1 < expression.Length &&
                    expression[index + 1] == '{'
                    ? 2
                    : 1;
                var closingDelimiter = delimiterLength == 2
                    ? "}}"
                    : "}";
                var closingIndex = expression.IndexOf(
                    closingDelimiter,
                    index + delimiterLength,
                    StringComparison.Ordinal);
                if (closingIndex < 0)
                {
                    var opening = delimiterLength == 2 ? "{{" : "{";
                    error = delimiterLength == 2
                        ? $"Unbalanced '{opening}' at position {index + 1}; close the template with '}}'."
                        : $"Unbalanced '{opening}' at position {index + 1}; close the token with '}}'.";
                    return false;
                }

                var nestedOpening = expression.IndexOf(
                    '{',
                    index + delimiterLength,
                    closingIndex - index - delimiterLength);
                if (nestedOpening >= 0)
                {
                    error =
                        $"Unbalanced '{{' at position {nestedOpening + 1}; nested template tokens are not supported.";
                    return false;
                }

                index = closingIndex + delimiterLength - 1;
                continue;
            }

            if (expression[index] == '}')
            {
                error =
                    $"Unbalanced '}}' at position {index + 1}; remove it or add a matching '{{'.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool IsMissingValue(string token, object? value) =>
        value is null ||
        value is string text && string.IsNullOrWhiteSpace(text) ||
        token.Equals("y", StringComparison.Ordinal) && value is int year && year <= 0;

    private static TemplateContext BuildContext(
        IMediaBindings bindings,
        bool strictVariables = false,
        bool omitMissingValues = false)
    {
        var context = new TemplateContext
        {
            MemberRenamer = member => member.Name,
            StrictVariables = strictVariables
        };
        var global = new ScriptObject();
        foreach (var pair in bindings.GetAllBindings())
        {
            if (omitMissingValues &&
                IsRequiredToken(pair.Key) &&
                IsMissingValue(pair.Key, pair.Value))
                continue;

            var value = IsMissingValue(pair.Key, pair.Value)
                ? OptionalTokenSentinel
                : pair.Value;
            global.SetValue(pair.Key, value, readOnly: false);
        }
        context.PushGlobal(global);

        // Register mm.* helper functions
        var helpers = new ExpressionFormatHelper();
        context.CurrentGlobal!.SetValue("mm", helpers, readOnly: false);

        return context;
    }

    private static TemplateContext BuildValidationContext()
    {
        var context = new TemplateContext
        {
            MemberRenamer = member => member.Name,
            StrictVariables = true
        };
        var global = new ScriptObject();
        foreach (var pair in SupportedBindingValues)
            global.SetValue(pair.Key, pair.Value, readOnly: false);

        global.SetValue("mm", new ExpressionFormatHelper(), readOnly: false);
        context.PushGlobal(global);
        return context;
    }

    private static IReadOnlyDictionary<string, object> BuildSupportedBindingValues()
    {
        var technicalInfo = new MediaTechnicalInfo(
            "5.1",
            "Profile 8",
            "HDR10",
            "1920x1080",
            "10bit",
            "HEVC",
            "AAC");
        var episodeBindings = MediaBindings.ForEpisode(
            new Episode(
                "Series",
                1,
                1,
                "Episode",
                AbsoluteNumber: 1,
                AirDate: new SimpleDate(2026, 1, 1),
                EndEpisode: 2),
            new SeriesInfo(
                "Series",
                "series-id",
                null,
                null,
                "Continuing",
                8.0,
                45,
                ["Genre"],
                StartDate: new SimpleDate(2026, 1, 1),
                ExternalIds: new ExternalIds("tt0000001", "1", "1", "1")),
            "episode.{edition-Extended}.mkv",
            technicalInfo);
        var movieBindings = MediaBindings.ForMovie(
            new Movie("Movie", 2026, TmdbId: 1, ImdbId: "tt0000001"),
            new MovieInfo(
                "Movie",
                2026,
                1,
                "tt0000001",
                null,
                null,
                null,
                8.0,
                120,
                "PG",
                ["Genre"],
                [new Person("Actor")],
                [new Person("Director", Job: "Director")]),
            "movie.mkv",
            technicalInfo);
        var musicBindings = MediaBindings.ForMusic(
            new MusicTrack(
                "Title",
                "Artist",
                "Album",
                "Album Artist",
                1,
                1,
                1,
                "Genre",
                2026,
                ["Featured Artist"]),
            "track.flac");

        return episodeBindings
            .GetAllBindings()
            .Concat(movieBindings.GetAllBindings())
            .Concat(musicBindings.GetAllBindings())
            .Where(pair => pair.Value is not null)
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.First().Value!,
                StringComparer.Ordinal);
    }

    private static string CleanOptionalTokenArtifacts(string rendered)
    {
        if (!rendered.Contains(OptionalTokenSentinel, StringComparison.Ordinal))
            return rendered.Trim();

        var cleaned = OptionalParenthesesPattern().Replace(rendered, string.Empty);
        cleaned = OptionalSquareBracketsPattern().Replace(cleaned, string.Empty);
        cleaned = OptionalBracesPattern().Replace(cleaned, string.Empty);
        cleaned = OptionalLabelledTagPattern().Replace(cleaned, string.Empty);
        cleaned = OptionalAfterHyphenPattern().Replace(cleaned, string.Empty);
        cleaned = OptionalBeforeHyphenPattern().Replace(cleaned, string.Empty);
        cleaned = cleaned.Replace(OptionalTokenSentinel, string.Empty, StringComparison.Ordinal);
        return RepeatedWhitespacePattern()
            .Replace(cleaned, " ")
            .Trim();
    }

    private static bool IsRequiredToken(string token) =>
        token is
            "n" or
            "y" or
            "s" or
            "e" or
            "s00" or
            "e00" or
            "s00e00" or
            "sxe" or
            "startEpisode" or
            "endEpisode";
}
