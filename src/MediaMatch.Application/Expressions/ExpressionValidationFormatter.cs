using System.Text.RegularExpressions;

namespace MediaMatch.Application.Expressions;

/// <summary>Converts expression-engine diagnostics into concise user-facing messages.</summary>
public static partial class ExpressionValidationFormatter
{
    [GeneratedRegex(@"`([^`]+)`[^`]*(?:was not found|not found)", RegexOptions.Compiled)]
    private static partial Regex MissingBacktickTokenPattern();

    [GeneratedRegex(@"'([^']+)'[^']*(?:was not found|not found)", RegexOptions.Compiled)]
    private static partial Regex MissingSingleQuoteTokenPattern();

    /// <summary>Formats a raw expression validation diagnostic for display in the UI.</summary>
    public static string Format(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return "The expression is invalid. Review the expression and try again.";

        var message = error.Trim();
        var unknownToken = MissingBacktickTokenPattern().Match(message);
        if (!unknownToken.Success)
            unknownToken = MissingSingleQuoteTokenPattern().Match(message);
        if (unknownToken.Success)
        {
            return
                $"Unknown token '{unknownToken.Groups[1].Value}'. Choose a token from the current category.";
        }

        const string unavailablePrefix = "Unknown or unavailable token";
        var unavailableIndex = message.IndexOf(unavailablePrefix, StringComparison.Ordinal);
        if (unavailableIndex >= 0)
        {
            var unavailable = message[unavailableIndex..];
            return unavailable.EndsWith("category.", StringComparison.Ordinal)
                ? unavailable
                : $"{unavailable.TrimEnd('.')} Choose a token from the current category.";
        }

        const string errorMarker = " : error : ";
        var markerIndex = message.IndexOf(errorMarker, StringComparison.Ordinal);
        if (markerIndex >= 0)
            message = message[(markerIndex + errorMarker.Length)..].Trim();

        return message;
    }
}
