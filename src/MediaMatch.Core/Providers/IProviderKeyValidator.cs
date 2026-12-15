namespace MediaMatch.Core.Providers;

/// <summary>Validates an unsaved provider credential without changing live settings.</summary>
public interface IProviderKeyValidator
{
    Task<ProviderKeyValidationResult> ValidateAsync(
        string providerId,
        string credential,
        string? secondaryCredential = null,
        CancellationToken ct = default);
}

/// <summary>User-safe outcome of a provider credential validation request.</summary>
public enum ProviderKeyValidationStatus
{
    Valid,
    InvalidKey,
    Unavailable
}

/// <summary>User-safe result of a provider credential validation request.</summary>
public sealed record ProviderKeyValidationResult(
    ProviderKeyValidationStatus Status,
    string? Message = null);
