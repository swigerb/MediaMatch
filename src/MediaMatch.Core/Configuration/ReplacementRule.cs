using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaMatch.Core.Configuration;

/// <summary>A regular-expression search and replacement pair.</summary>
[JsonConverter(typeof(ReplacementRuleJsonConverter))]
public sealed class ReplacementRule : IEquatable<ReplacementRule>
{
    private readonly string? _legacyText;
    private readonly string? _search;
    private readonly string? _replace;

    public ReplacementRule(string search, string replace)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(replace);
        if (search.Length == 0)
            throw new ArgumentException("A replacement rule SEARCH cannot be empty.", nameof(search));

        _search = search;
        _replace = replace;
    }

    private ReplacementRule(string legacyText) => _legacyText = legacyText;

    public string Search =>
        _search ?? throw InvalidLegacyRule();

    public string Replace =>
        _replace ?? throw InvalidLegacyRule();

    /// <summary>Parses the legacy and command-line SEARCH=REPLACE representation.</summary>
    public static ReplacementRule Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var separator = FindSeparator(value);
        if (separator < 1)
        {
            throw new ArgumentException(
                $"Replacement '{value}' must use SEARCH=REPLACEMENT syntax.",
                nameof(value));
        }

        return new(value[..separator], value[(separator + 1)..]);
    }

    public override bool Equals(object? obj) =>
        obj is ReplacementRule rule && Equals(rule);

    public bool Equals(ReplacementRule? other)
    {
        if (other is null)
            return false;
        if (_legacyText is not null || other._legacyText is not null)
        {
            return _legacyText is not null &&
                _legacyText == other._legacyText;
        }

        return Search == other.Search && Replace == other.Replace;
    }

    public override int GetHashCode() =>
        _legacyText is not null
            ? HashCode.Combine(typeof(ReplacementRule), _legacyText)
            : HashCode.Combine(Search, Replace);

    public override string ToString() => _legacyText ?? ToDelimitedString();

    /// <summary>Formats a rule for legacy command-line and diagnostic boundaries.</summary>
    public string ToDelimitedString() =>
        _legacyText ?? $"{Search}={Replace}";

    internal bool RequiresStructuredJson() =>
        _legacyText is null && FindSeparator(Search) >= 0;

    internal static ReplacementRule FromLegacyText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
            throw new ArgumentException("A replacement rule SEARCH cannot be empty.", nameof(value));
        if (FindSeparator(value) >= 0)
            throw new ArgumentException(
                $"Replacement '{value}' has a separator and must be parsed.",
                nameof(value));

        return new ReplacementRule(value);
    }

    internal static int FindSeparator(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] != '=')
                continue;

            var precedingBackslashes = 0;
            for (var cursor = index - 1; cursor >= 0 && value[cursor] == '\\'; cursor--)
                precedingBackslashes++;
            if (precedingBackslashes % 2 == 0)
                return index;
        }

        return -1;
    }

    private ArgumentException InvalidLegacyRule() =>
        new($"Invalid replacement rule '{_legacyText}': expected SEARCH=REPLACE syntax.");
}

/// <summary>Reads legacy strings and writes compact legacy strings when lossless.</summary>
public sealed class ReplacementRuleJsonConverter : JsonConverter<ReplacementRule>
{
    public override ReplacementRule Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString()!;
            var separator = ReplacementRule.FindSeparator(value);
            if (separator < 0)
            {
                try
                {
                    return ReplacementRule.FromLegacyText(value);
                }
                catch (ArgumentException ex)
                {
                    throw new JsonException(ex.Message, ex);
                }
            }

            try
            {
                return ReplacementRule.Parse(value);
            }
            catch (ArgumentException ex)
            {
                throw new JsonException(ex.Message, ex);
            }
        }

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A replacement rule must be a string or object.");

        using var document = JsonDocument.ParseValue(ref reader);
        string? search = null;
        string? replacement = null;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Name.Equals("search", StringComparison.OrdinalIgnoreCase))
                search = ReadString(property);
            else if (property.Name.Equals("replace", StringComparison.OrdinalIgnoreCase))
                replacement = ReadString(property);
        }

        if (search is null || replacement is null)
            throw new JsonException(
                "A structured replacement rule requires string 'search' and 'replace' properties.");
        if (search.Length == 0)
            throw new JsonException("A replacement rule SEARCH cannot be empty.");

        return new ReplacementRule(search, replacement);
    }

    public override void Write(
        Utf8JsonWriter writer,
        ReplacementRule value,
        JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        if (!value.RequiresStructuredJson())
        {
            writer.WriteStringValue(value.ToDelimitedString());
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("search", value.Search);
        writer.WriteString("replace", value.Replace);
        writer.WriteEndObject();
    }

    private static string ReadString(JsonProperty property)
    {
        if (property.Value.ValueKind != JsonValueKind.String)
            throw new JsonException(
                $"Replacement rule property '{property.Name}' must be a string.");
        return property.Value.GetString()!;
    }
}
