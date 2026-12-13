namespace MediaMatch.Core.Providers;

/// <summary>
/// Identifies metadata providers whose configuration can be inspected before a request.
/// </summary>
public interface IConfiguredMetadataProvider
{
    /// <summary>Gets a value indicating whether the provider is ready to make requests.</summary>
    bool IsConfigured { get; }
}
