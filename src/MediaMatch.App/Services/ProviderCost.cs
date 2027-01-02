namespace MediaMatch.App.Services;

/// <summary>Whether a provider's API key costs money.</summary>
public enum ProviderCostKind
{
    Free,
    Paid,
}

/// <summary>What a provider costs, shown as a badge next to its name in Settings.</summary>
/// <param name="provider">The provider's name, which is also the shown name unless <paramref name="nameKey"/> is given.</param>
/// <param name="kind">Whether the provider is free or paid.</param>
/// <param name="detailsKey">The resource with the limits and what signing up involves.</param>
/// <param name="nameKey">The resource with the translated name of the row, when it is not a product name.</param>
public sealed class ProviderCost(string provider, ProviderCostKind kind, string detailsKey, string? nameKey = null)
{
    /// <summary>Gets the provider's name.</summary>
    public string Provider { get; } = provider;

    /// <summary>Gets the name of the provider's row as Settings shows it.</summary>
    public string Name => nameKey is null ? Provider : UiText.Get(nameKey);

    /// <summary>Gets whether the provider is free or paid.</summary>
    public ProviderCostKind Kind { get; } = kind;

    /// <summary>Gets the badge text, "Free" or "Paid". The Help page refers to these words.</summary>
    public string Label => UiText.Get(Kind == ProviderCostKind.Free ? "SettingsProviderCostFree" : "SettingsProviderCostPaid");

    /// <summary>Gets the limits and what signing up involves.</summary>
    public string Details => UiText.Get(detailsKey);

    /// <summary>Gets the name screen readers announce for the provider's row, including the cost.</summary>
    public string AccessibleName => UiText.Format("SettingsProviderCostAccessibleName", Name, Label);
}

/// <summary>
/// The cost of each provider in Settings. Update a provider here and in its details string
/// (the *Cost strings in every Resources.resw) when its terms change.
/// </summary>
/// <remarks>
/// Checked on the providers' own pages on 1 January 2027:
/// IMDb https://developer.imdb.com/non-commercial-datasets/ ("for personal and non-commercial use"),
/// TMDB https://developer.themoviedb.org/docs/faq ("free to use for non-commercial purposes"),
/// OMDb https://www.omdbapi.com/apikey.aspx ("FREE! (1,000 daily limit)", Patreon for more),
/// TheTVDB https://thetvdb.com/api-information/signup ("Free - requires attribution" under $50k a year)
/// and https://thetvdb.com/subscribe (the PIN comes with a paid subscription),
/// OpenSubtitles https://opensubtitles.tawk.help/article/about-the-api ("API access is free for everyone", with
/// "Without an account: You can download up to 5 subtitles per day"; Media Match never logs in, so an account
/// or VIP package doesn't raise it),
/// AcoustID https://acoustid.org/webservice ("provided for free for non-commercial use only"),
/// OpenAI https://platform.openai.com/docs/pricing and Azure OpenAI
/// https://azure.microsoft.com/pricing/details/azure-openai/ (pay per token),
/// Ollama https://github.com/ollama/ollama/blob/main/LICENSE (MIT, runs on your own computer).
/// </remarks>
public static class ProviderCosts
{
    public static ProviderCost LocalOfflineIndex { get; } = new(
        "Local Offline Index", ProviderCostKind.Free, "SettingsPageSettingsLocalOfflineIndexCost",
        "SettingsPageSettingsLocalOfflineIndexName");

    public static ProviderCost Tmdb { get; } = new("TMDB", ProviderCostKind.Free, "SettingsPageSettingsTmdbProviderCost");

    public static ProviderCost Omdb { get; } = new("OMDb", ProviderCostKind.Free, "SettingsPageSettingsOmdbProviderCost");

    public static ProviderCost Tvdb { get; } = new("TVDB", ProviderCostKind.Free, "SettingsPageSettingsTvdbProviderCost");

    public static ProviderCost OpenSubtitles { get; } =
        new("OpenSubtitles", ProviderCostKind.Free, "SettingsPageSettingsOpenSubtitlesProviderCost");

    public static ProviderCost AcoustId { get; } =
        new("AcoustID", ProviderCostKind.Free, "SettingsPageMusicKeyCost", "SettingsPageMusicKeyName");

    public static ProviderCost OpenAi { get; } = new("OpenAI", ProviderCostKind.Paid, "SettingsPageAiOpenAiCost");

    public static ProviderCost AzureOpenAi { get; } =
        new("Azure OpenAI", ProviderCostKind.Paid, "SettingsPageAiAzureOpenAiCost");

    public static ProviderCost Ollama { get; } = new("Ollama", ProviderCostKind.Free, "SettingsPageAiOllamaCost");

    /// <summary>Gets every provider Settings labels, in the order the page shows them.</summary>
    public static IReadOnlyList<ProviderCost> All { get; } =
        new[] { LocalOfflineIndex, Tmdb, Omdb, Tvdb, OpenSubtitles, AcoustId, OpenAi, AzureOpenAi, Ollama };
}
