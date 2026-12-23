using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaMatch.CLI.Tests.E2E;

/// <summary>
/// Validates JSON against the subset of JSON Schema 2020-12 used by the committed CLI schemas:
/// type, const, enum, properties, required, additionalProperties, items, minItems, minimum,
/// maximum, minLength, maxLength, pattern, format (date-time, uuid, uri), anyOf, and local $ref.
/// Unsupported keywords fail loudly so a schema never silently validates less than it says.
/// </summary>
internal static class JsonSchemaSubset
{
    private static readonly HashSet<string> SupportedKeywords =
    [
        "$schema", "$id", "$defs", "$ref", "$comment", "title", "description",
        "type", "const", "enum", "properties", "required", "additionalProperties", "items",
        "minItems", "maxItems", "minimum", "maximum", "minLength", "maxLength", "pattern", "format", "anyOf"
    ];

    public static IReadOnlyList<string> Validate(JsonElement schemaRoot, JsonElement instance)
    {
        var errors = new List<string>();
        Validate(schemaRoot, schemaRoot, instance, "$", errors);
        return errors;
    }

    private static void Validate(
        JsonElement root,
        JsonElement schema,
        JsonElement instance,
        string path,
        List<string> errors)
    {
        if (schema.ValueKind == JsonValueKind.True)
            return;
        if (schema.ValueKind == JsonValueKind.False)
        {
            errors.Add($"{path}: no value is allowed here.");
            return;
        }

        foreach (var keyword in schema.EnumerateObject())
        {
            if (!SupportedKeywords.Contains(keyword.Name))
                throw new NotSupportedException($"Schema keyword '{keyword.Name}' is not supported by JsonSchemaSubset.");
        }

        if (schema.TryGetProperty("$ref", out var reference))
            Validate(root, Resolve(root, reference.GetString()!), instance, path, errors);

        if (schema.TryGetProperty("type", out var type) && !MatchesType(type, instance))
        {
            errors.Add($"{path}: expected type {type.GetRawText()} but found {instance.ValueKind}.");
            return;
        }

        if (schema.TryGetProperty("const", out var constant) && !JsonEquals(constant, instance))
            errors.Add($"{path}: expected constant {constant.GetRawText()} but found {instance.GetRawText()}.");

        if (schema.TryGetProperty("enum", out var values) &&
            !values.EnumerateArray().Any(value => JsonEquals(value, instance)))
        {
            errors.Add($"{path}: {instance.GetRawText()} is not one of {values.GetRawText()}.");
        }

        if (schema.TryGetProperty("anyOf", out var anyOf))
        {
            var matched = anyOf.EnumerateArray().Any(option =>
            {
                var optionErrors = new List<string>();
                Validate(root, option, instance, path, optionErrors);
                return optionErrors.Count == 0;
            });
            if (!matched)
                errors.Add($"{path}: value does not match any allowed shape.");
        }

        switch (instance.ValueKind)
        {
            case JsonValueKind.Object:
                ValidateObject(root, schema, instance, path, errors);
                break;
            case JsonValueKind.Array:
                if (schema.TryGetProperty("minItems", out var minItems) &&
                    instance.GetArrayLength() < minItems.GetInt32())
                {
                    errors.Add($"{path}: expected at least {minItems.GetInt32()} item(s).");
                }

                if (schema.TryGetProperty("maxItems", out var maxItems) &&
                    instance.GetArrayLength() > maxItems.GetInt32())
                {
                    errors.Add($"{path}: expected at most {maxItems.GetInt32()} item(s) but found {instance.GetRawText()}.");
                }

                if (schema.TryGetProperty("items", out var items))
                {
                    var index = 0;
                    foreach (var item in instance.EnumerateArray())
                        Validate(root, items, item, $"{path}[{index++}]", errors);
                }

                break;
            case JsonValueKind.String:
                ValidateString(schema, instance.GetString()!, path, errors);
                break;
            case JsonValueKind.Number:
                var number = instance.GetDouble();
                if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDouble())
                    errors.Add($"{path}: {number} is below the minimum {minimum.GetDouble()}.");
                if (schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDouble())
                    errors.Add($"{path}: {number} is above the maximum {maximum.GetDouble()}.");
                break;
        }
    }

    private static void ValidateObject(
        JsonElement root,
        JsonElement schema,
        JsonElement instance,
        string path,
        List<string> errors)
    {
        if (schema.TryGetProperty("required", out var required))
        {
            foreach (var name in required.EnumerateArray().Select(name => name.GetString()!))
            {
                if (!instance.TryGetProperty(name, out _))
                    errors.Add($"{path}: missing required property '{name}'.");
            }
        }

        schema.TryGetProperty("properties", out var properties);
        var hasAdditional = schema.TryGetProperty("additionalProperties", out var additional);
        foreach (var property in instance.EnumerateObject())
        {
            var childPath = $"{path}.{property.Name}";
            if (properties.ValueKind == JsonValueKind.Object &&
                properties.TryGetProperty(property.Name, out var propertySchema))
            {
                Validate(root, propertySchema, property.Value, childPath, errors);
            }
            else if (hasAdditional)
            {
                Validate(root, additional, property.Value, childPath, errors);
            }
        }
    }

    private static void ValidateString(JsonElement schema, string value, string path, List<string> errors)
    {
        if (schema.TryGetProperty("minLength", out var minLength) && value.Length < minLength.GetInt32())
            errors.Add($"{path}: string is shorter than {minLength.GetInt32()}.");
        if (schema.TryGetProperty("maxLength", out var maxLength) && value.Length > maxLength.GetInt32())
            errors.Add($"{path}: string is longer than {maxLength.GetInt32()}.");
        if (schema.TryGetProperty("pattern", out var pattern) &&
            !Regex.IsMatch(value, pattern.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            errors.Add($"{path}: '{value}' does not match /{pattern.GetString()}/.");
        }

        if (!schema.TryGetProperty("format", out var format))
            return;
        var valid = format.GetString() switch
        {
            "date-time" => value.Contains('T', StringComparison.Ordinal) &&
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
            "uuid" => Guid.TryParseExact(value, "D", out _),
            "uri" => Uri.TryCreate(value, UriKind.Absolute, out _),
            var other => throw new NotSupportedException($"Schema format '{other}' is not supported.")
        };
        if (!valid)
            errors.Add($"{path}: '{value}' is not a valid {format.GetString()}.");
    }

    private static bool MatchesType(JsonElement type, JsonElement instance) =>
        type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Any(candidate => MatchesType(candidate.GetString()!, instance))
            : MatchesType(type.GetString()!, instance);

    private static bool MatchesType(string type, JsonElement instance) =>
        type switch
        {
            "object" => instance.ValueKind == JsonValueKind.Object,
            "array" => instance.ValueKind == JsonValueKind.Array,
            "string" => instance.ValueKind == JsonValueKind.String,
            "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => instance.ValueKind == JsonValueKind.Null,
            "number" => instance.ValueKind == JsonValueKind.Number,
            "integer" => instance.ValueKind == JsonValueKind.Number && instance.TryGetInt64(out _),
            _ => throw new NotSupportedException($"Schema type '{type}' is not supported.")
        };

    private static bool JsonEquals(JsonElement left, JsonElement right) =>
        JsonElement.DeepEquals(left, right);

    private static JsonElement Resolve(JsonElement root, string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
            throw new NotSupportedException($"Only local references are supported: {reference}");
        var current = root;
        foreach (var segment in reference[2..].Split('/'))
            current = current.GetProperty(segment);
        return current;
    }
}
