using MediaMatch.Core.Providers;

namespace MediaMatch.Core.Services;

public sealed record ProviderCapability(
    string Id, string DisplayName, MediaKinds SupportedKinds, ProviderAuthMode AuthMode, bool IsConfigured);

public interface IProviderCapabilitySource
{
    ProviderCapability Capability { get; }
}

/// <summary>Shared inventory. Music and subtitle services are not video matching choices.</summary>
public interface IProviderCatalog
{
    IReadOnlyList<IMediaMetadataProvider> Providers { get; }

    IReadOnlyList<ProviderCapability> Capabilities { get; }
}

/// <summary>Authoritative catalog of registered unified metadata providers.</summary>
public interface IMediaProviderRegistry : IProviderCatalog
{
    IReadOnlyList<IMediaMetadataProvider> GetProviders(MediaKinds kind);

    IMediaMetadataProvider? Find(string id);
}
