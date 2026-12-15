namespace MediaMatch.Core.Providers;

/// <summary>Describes the credential or local-data requirement of a provider.</summary>
public enum ProviderAuthMode
{
    Keyless,
    LocalIndex,
    ApiKey,
    SubscriberPin
}
