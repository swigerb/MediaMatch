using System.Text.RegularExpressions;
using MediaMatch.Core.Expressions;
using Scriban;
using Scriban.Runtime;

namespace MediaMatch.Application.Expressions;

/// <summary>
/// Expression engine using Scriban templates.
/// Supports shorthand expressions like "{n} ({y})/Season {s00}/{n} - {s00e00} - {t}"
/// which are auto-converted to Scriban syntax "{{n}} ({{y}})/Season {{s00}}/{{n}} - {{s00e00}} - {{t}}".
/// </summary>
public partial class ScribanExpressionEngine : IExpressionEngine
{
    internal const string OptionalTokenSentinel = "\uE000";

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

    [GeneratedRegex(@"\s+-\s*\uE000", RegexOptions.Compiled)]
    private static partial Regex OptionalAfterHyphenPattern();

    [GeneratedRegex(@"\uE000\s+-\s*", RegexOptions.Compiled)]
    private static partial Regex OptionalBeforeHyphenPattern();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex RepeatedWhitespacePattern();

    /// <inheritdoc />
    public string Evaluate(string expression, IMediaBindings bindings)
    {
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
        var scribanExpr = ConvertFromFileBotSyntax(expression);
        var template = Template.Parse(scribanExpr);

        if (template.HasErrors)
        {
            error = string.Join("; ", template.Messages.Select(m => m.Message));
            return false;
        }

        error = null;
        return true;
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
                char.IsLetterOrDigit(character)))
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

        error = null;
        return true;
    }

    /// <summary>
    /// Convert shorthand {var} expressions to Scriban {{var}} syntax.
    /// Only converts single-brace patterns that look like variable references.
    /// Already-doubled braces are left untouched.
    /// </summary>
    public static string ConvertFromFileBotSyntax(string fileBotExpression) =>
        FileBotVarPattern().Replace(fileBotExpression, "{{$1}}");

    private static bool IsMissingValue(string token, object? value) =>
        value is null ||
        value is string text && string.IsNullOrWhiteSpace(text) ||
        token.Equals("y", StringComparison.Ordinal) && value is int year && year <= 0;

    private static TemplateContext BuildContext(IMediaBindings bindings)
    {
        var context = new TemplateContext { MemberRenamer = member => member.Name };
        var global = new ScriptObject();
        foreach (var pair in bindings.GetAllBindings())
        {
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

    private static string CleanOptionalTokenArtifacts(string rendered)
    {
        if (!rendered.Contains(OptionalTokenSentinel, StringComparison.Ordinal))
            return rendered.Trim();

        var cleaned = OptionalParenthesesPattern().Replace(rendered, string.Empty);
        cleaned = OptionalSquareBracketsPattern().Replace(cleaned, string.Empty);
        cleaned = OptionalBracesPattern().Replace(cleaned, string.Empty);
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
