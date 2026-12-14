using MediaMatch.Core.Configuration;

namespace MediaMatch.Application.Detection;

/// <summary>Options applied to parsed public metadata before provider matching.</summary>
public sealed record ParsedMetadataTransformOptions(
    IReadOnlyList<ReplacementRule> ReplacementRulesBefore)
{
    /// <summary>Gets an option set that leaves parsed metadata unchanged.</summary>
    public static ParsedMetadataTransformOptions None { get; } =
        new(Array.Empty<ReplacementRule>());

    /// <summary>Gets whether any parsed metadata transformation is requested.</summary>
    public bool HasReplacements => ReplacementRulesBefore.Count > 0;

    /// <summary>Gets a legacy-compatible string view for command-host integrations.</summary>
    public IReadOnlyList<string> ReplacementsBefore =>
        ReplacementRulesBefore.Select(rule => rule.ToDelimitedString()).ToArray();
}
