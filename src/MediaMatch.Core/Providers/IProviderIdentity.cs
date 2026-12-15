namespace MediaMatch.Core.Providers;

/// <summary>Exposes the stable registry identifier for a provider implementation.</summary>
public interface IProviderIdentity
{
    string ProviderId { get; }
}
