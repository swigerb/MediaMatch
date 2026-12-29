namespace MediaMatch.Core.Configuration;

/// <summary>
/// Settings for the AI service that suggests matches for files Media Match couldn't identify.
/// </summary>
public sealed class LlmConfiguration
{
    /// <summary>The OpenAI model used when the user doesn't name one.</summary>
    public const string DefaultOpenAiModel = "gpt-6-luna";

    /// <summary>The Ollama model used when the user doesn't name one.</summary>
    public const string DefaultOllamaModel = "gemma4:e2b";

    /// <summary>The address of an Ollama server on this computer.</summary>
    public const string DefaultOllamaEndpoint = "http://localhost:11434";

    /// <summary>Which AI service to use. Off by default.</summary>
    public LlmProviderType Provider { get; set; } = LlmProviderType.None;

    /// <summary>OpenAI API key.</summary>
    public string OpenAiApiKey { get; set; } = string.Empty;

    /// <summary>OpenAI model name.</summary>
    public string OpenAiModel { get; set; } = DefaultOpenAiModel;

    /// <summary>Azure OpenAI endpoint URL (e.g. https://myresource.openai.azure.com/).</summary>
    public string AzureOpenAiEndpoint { get; set; } = string.Empty;

    /// <summary>Azure OpenAI API key.</summary>
    public string AzureOpenAiApiKey { get; set; } = string.Empty;

    /// <summary>Azure OpenAI deployment name.</summary>
    public string AzureOpenAiDeployment { get; set; } = string.Empty;

    /// <summary>Ollama endpoint URL.</summary>
    public string OllamaEndpoint { get; set; } = DefaultOllamaEndpoint;

    /// <summary>Ollama model name.</summary>
    public string OllamaModel { get; set; } = DefaultOllamaModel;

    /// <summary>
    /// The <see cref="LlmDestination.ConsentKey"/> of the online service that may receive file names
    /// without asking each time. It stops counting as soon as another service or address is chosen.
    /// </summary>
    public string AllowedDestination { get; set; } = string.Empty;

    /// <summary>
    /// Gets where file names would be sent, or <see langword="null"/> when no service is chosen or
    /// its setup is incomplete.
    /// </summary>
    public LlmDestination? GetDestination() => Provider switch
    {
        LlmProviderType.OpenAI when HasText(OpenAiApiKey) && HasText(OpenAiModel) =>
            new LlmDestination("OpenAI", "api.openai.com", LeavesComputer: true),
        LlmProviderType.AzureOpenAI when HasText(AzureOpenAiApiKey) && HasText(AzureOpenAiDeployment) &&
            TryParseAddress(AzureOpenAiEndpoint, requireHttps: true, out var azure) =>
            new LlmDestination("Azure OpenAI", azure.Authority, LeavesComputer: true),
        LlmProviderType.Ollama when HasText(OllamaModel) &&
            TryParseAddress(OllamaEndpoint, requireHttps: false, out var ollama) =>
            // Ollama passes prompts for its cloud models on to ollama.com, even from this computer.
            (ollama.IsLoopback, IsOllamaCloudModel(OllamaModel)) switch
            {
                (true, false) => new LlmDestination("Ollama", ollama.Authority, LeavesComputer: false),
                (true, true) => new LlmDestination("Ollama", "ollama.com", LeavesComputer: true),
                (false, false) => new LlmDestination("Ollama", ollama.Authority, LeavesComputer: true),
                (false, true) => new LlmDestination("Ollama", $"{ollama.Authority}, ollama.com", LeavesComputer: true)
            },
        _ => null
    };

    /// <summary>Gets whether file names may be sent to <paramref name="destination"/> without asking.</summary>
    public bool Allows(LlmDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return !destination.LeavesComputer ||
            string.Equals(AllowedDestination, destination.ConsentKey, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parses a service address. Keys are only sent over HTTPS.</summary>
    public static bool TryParseAddress(string? value, bool requireHttps, out Uri address)
    {
        address = null!;
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var parsed) ||
            parsed.Scheme != Uri.UriSchemeHttps && (requireHttps || parsed.Scheme != Uri.UriSchemeHttp) ||
            parsed.Host.Length == 0 ||
            parsed.UserInfo.Length > 0)
        {
            return false;
        }

        address = parsed;
        return true;
    }

    // Cloud models are named like "gemma4:cloud" or "gpt-oss:120b-cloud".
    private static bool IsOllamaCloudModel(string model) =>
        model.Trim().EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) ||
        model.Trim().EndsWith("-cloud", StringComparison.OrdinalIgnoreCase);

    private static bool HasText(string? value) => !string.IsNullOrWhiteSpace(value);
}

/// <summary>Where file names are sent for a suggestion.</summary>
/// <param name="ServiceName">The product name of the AI service.</param>
/// <param name="Host">The host that receives the file name.</param>
/// <param name="LeavesComputer">Whether the file name leaves this computer, which needs consent.</param>
public sealed record LlmDestination(string ServiceName, string Host, bool LeavesComputer)
{
    /// <summary>Identifies this service and host in a saved consent.</summary>
    public string ConsentKey => $"{ServiceName}|{Host}";
}

/// <summary>
/// Available LLM provider types.
/// </summary>
public enum LlmProviderType
{
    /// <summary>No LLM provider configured.</summary>
    None = 0,

    /// <summary>OpenAI API provider.</summary>
    OpenAI = 1,

    /// <summary>Azure OpenAI Service provider.</summary>
    AzureOpenAI = 2,

    /// <summary>Ollama local LLM provider.</summary>
    Ollama = 3
}
