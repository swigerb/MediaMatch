namespace MediaMatch.Application.Detection;

/// <summary>Options applied to parsed public metadata before provider matching.</summary>
public sealed record ParsedMetadataTransformOptions(
    IReadOnlyList<string> ReplacementsBefore)
{
    /// <summary>Gets an option set that leaves parsed metadata unchanged.</summary>
    public static ParsedMetadataTransformOptions None { get; } = new([]);

    /// <summary>Gets whether any parsed metadata transformation is requested.</summary>
    public bool HasReplacements => ReplacementsBefore.Count > 0;
}
