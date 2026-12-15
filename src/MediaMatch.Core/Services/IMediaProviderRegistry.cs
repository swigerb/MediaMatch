using MediaMatch.Core.Providers;

namespace MediaMatch.Core.Services;

/// <summary>Authoritative catalog of registered unified metadata providers.</summary>
public interface IMediaProviderRegistry
{
    IReadOnlyList<IMediaMetadataProvider> Providers { get; }

    IReadOnlyList<IMediaMetadataProvider> GetProviders(MediaKinds kind);

    IMediaMetadataProvider? Find(string id);
}
