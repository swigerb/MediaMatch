using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaMatch.Core.Configuration;

/// <summary>A regular-expression search and replacement pair.</summary>
[JsonConverter(typeof(ReplacementRuleJsonConverter))]
public sealed class ReplacementRule : IEquatable<ReplacementRule>
{
    public ReplacementRule(string search, string replace)
    {
        Search = search;
        Replace = replace;
    }

    public string Search { get; }

    public string Replace { get; }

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

    public static implicit operator ReplacementRule(string value) => Parse(value);

    public override bool Equals(object? obj) =>
        obj switch
        {
            ReplacementRule rule => Equals(rule),
            string text when TryParse(text, out var rule) => Equals(rule),
            _ => false
        };

    public bool Equals(ReplacementRule? other) =>
        other is not null &&
        Search == other.Search &&
        Replace == other.Replace;

    public override int GetHashCode() => HashCode.Combine(Search, Replace);

    public override string ToString() => ToDelimitedString();

    /// <summary>Formats a rule for legacy command-line and diagnostic boundaries.</summary>
    public string ToDelimitedString() => $"{Search}={Replace}";

    internal bool RequiresStructuredJson() =>
        FindSeparator(Search) >= 0;

    private static int FindSeparator(string value)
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

    private static bool TryParse(string value, out ReplacementRule? rule)
    {
        try
        {
            rule = Parse(value);
            return true;
        }
        catch (ArgumentException)
        {
            rule = null;
            return false;
        }
    }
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
            try
            {
                return ReplacementRule.Parse(reader.GetString()!);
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
