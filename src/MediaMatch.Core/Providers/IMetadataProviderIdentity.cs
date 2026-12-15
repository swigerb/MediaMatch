namespace MediaMatch.Core.Providers;

/// <summary>Stable identity shared by legacy and unified metadata providers.</summary>
public interface IMetadataProviderIdentity
{
    string ProviderId { get; }
}
