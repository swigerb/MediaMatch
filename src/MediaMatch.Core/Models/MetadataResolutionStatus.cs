namespace MediaMatch.Core.Models;

/// <summary>Typed outcome of metadata-provider resolution.</summary>
public enum MetadataResolutionStatus
{
    Success,
    NoMatch,
    NotConfigured,
    ProviderUnavailable
}
