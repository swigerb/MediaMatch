using FluentAssertions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Core.Tests.Models;

public sealed class LlmConfigurationTests
{
    [Fact]
    public void DefaultValues_AreSet()
    {
        var config = new LlmConfiguration();
        config.Provider.Should().Be(LlmProviderType.None);
        config.OpenAiModel.Should().Be("gpt-6-luna");
        config.OllamaEndpoint.Should().Be("http://localhost:11434");
        config.OllamaModel.Should().Be("gemma4:e2b");
        config.AllowedDestination.Should().BeEmpty();
        config.GetDestination().Should().BeNull();
    }

    [Theory]
    [InlineData("http://localhost:11434", "gemma4:e2b", "localhost:11434", false)]
    [InlineData("http://127.0.0.1:11434/", "gemma4:e2b", "127.0.0.1:11434", false)]
    [InlineData("http://192.168.1.20:11434", "gemma4:e2b", "192.168.1.20:11434", true)]
    [InlineData("http://localhost:11434", "gemma4:cloud", "ollama.com", true)]
    [InlineData("http://localhost:11434", "gpt-oss:120b-cloud", "ollama.com", true)]
    public void GetDestination_Ollama_NamesWhoReceivesTheFileName(
        string endpoint, string model, string host, bool leavesComputer)
    {
        var config = new LlmConfiguration
        {
            Provider = LlmProviderType.Ollama, OllamaEndpoint = endpoint, OllamaModel = model
        };

        var destination = config.GetDestination();

        destination.Should().Be(new LlmDestination("Ollama", host, leavesComputer));
        config.Allows(destination!).Should().Be(!leavesComputer);
    }

    [Theory]
    [InlineData("", "deployment", "key")]
    [InlineData("http://example.openai.azure.com", "deployment", "key")]
    [InlineData("https://user:password@example.openai.azure.com", "deployment", "key")]
    [InlineData("https://example.openai.azure.com", " ", "key")]
    [InlineData("https://example.openai.azure.com", "deployment", "")]
    public void GetDestination_IncompleteAzureSetup_IsOff(string endpoint, string deployment, string key) =>
        new LlmConfiguration
        {
            Provider = LlmProviderType.AzureOpenAI,
            AzureOpenAiEndpoint = endpoint,
            AzureOpenAiDeployment = deployment,
            AzureOpenAiApiKey = key
        }.GetDestination().Should().BeNull();

    [Fact]
    public void Allows_AnotherServiceOrAddress_NeedsNewConsent()
    {
        var config = new LlmConfiguration
        {
            Provider = LlmProviderType.AzureOpenAI,
            AzureOpenAiEndpoint = "https://first.openai.azure.com",
            AzureOpenAiDeployment = "deployment",
            AzureOpenAiApiKey = "key",
            OpenAiApiKey = "key"
        };
        config.Allows(config.GetDestination()!).Should().BeFalse();
        config.AllowedDestination = config.GetDestination()!.ConsentKey;
        config.Allows(config.GetDestination()!).Should().BeTrue();

        config.AzureOpenAiEndpoint = "https://second.openai.azure.com";
        config.Allows(config.GetDestination()!).Should().BeFalse();

        config.Provider = LlmProviderType.OpenAI;
        config.Allows(config.GetDestination()!).Should().BeFalse();
    }

    [Fact]
    public void LlmProviderType_Values()
    {
        ((int)LlmProviderType.None).Should().Be(0);
        ((int)LlmProviderType.OpenAI).Should().Be(1);
        ((int)LlmProviderType.AzureOpenAI).Should().Be(2);
        ((int)LlmProviderType.Ollama).Should().Be(3);
    }
}

public sealed class AniDbConfigurationTests
{
    [Fact]
    public void DefaultValues_AreSet()
    {
        var config = new AniDbConfiguration();
        config.BaseUrl.Should().Contain("anidb.net");
        config.RateLimitIntervalMs.Should().Be(2100);
        config.MappingCacheHours.Should().Be(24);
        config.MaxRetries.Should().Be(3);
        config.TimeoutSeconds.Should().Be(30);
        config.ProtocolVersion.Should().Be(1);
        config.ClientVersion.Should().Be(1);
    }

    [Fact]
    public void TvdbMappingUrl_PointsToAnimeListsRepo()
    {
        var config = new AniDbConfiguration();
        config.TvdbMappingUrl.Should().Contain("anime-list");
    }
}

public sealed class PerformanceSettingsTests
{
    [Fact]
    public void DefaultValues_AreReasonable()
    {
        var settings = new PerformanceSettings();
        settings.MaxScanThreads.Should().BeGreaterThan(0);
        settings.NetworkConcurrency.Should().Be(2);
        settings.MaxDirectoryDepth.Should().Be(20);
        settings.EnableLazyMetadata.Should().BeTrue();
    }
}

public sealed class AppSettingsNewFeaturesTests
{
    [Fact]
    public void LocalImdbIndex_DefaultsToExplicitOptOut()
    {
        var settings = new AppSettings();

        settings.Metadata.LocalImdbIndex.Enabled.Should().BeFalse();
        settings.Metadata.LocalImdbIndex.IncludeTv.Should().BeFalse();
        settings.Metadata.LocalImdbIndex.IncludeAdult.Should().BeFalse();
    }

    [Fact]
    public void EnableOpportunisticMode_DefaultTrue()
    {
        var settings = new AppSettings();
        settings.EnableOpportunisticMode.Should().BeTrue();
    }

    [Fact]
    public void PreferLocalMetadata_DefaultTrue()
    {
        var settings = new AppSettings();
        settings.PreferLocalMetadata.Should().BeTrue();
    }

    [Fact]
    public void MultiEpisodeNaming_DefaultPlex()
    {
        var settings = new AppSettings();
        settings.MultiEpisodeNaming.Should().Be(MultiEpisodeNamingStrategy.Plex);
    }

    [Fact]
    public void MusicRenamePattern_HasDefault()
    {
        var settings = new AppSettings();
        settings.MusicRenamePattern.Should().Contain("{albumartist}");
        settings.MusicRenamePattern.Should().Contain("{track");
    }

    [Fact]
    public void PostProcessActions_DefaultEmpty()
    {
        var settings = new AppSettings();
        settings.PostProcessActions.Should().BeEmpty();
    }

    [Fact]
    public void Presets_DefaultEmpty()
    {
        var settings = new AppSettings();
        settings.Presets.Should().BeEmpty();
    }

    [Fact]
    public void PlexSettings_DefaultEmpty()
    {
        var settings = new AppSettings();
        settings.Plex.Url.Should().BeEmpty();
        settings.Plex.Token.Should().BeEmpty();
        settings.Plex.LibrarySectionIds.Should().BeEmpty();
    }

    [Fact]
    public void JellyfinSettings_DefaultEmpty()
    {
        var settings = new AppSettings();
        settings.Jellyfin.Url.Should().BeEmpty();
        settings.Jellyfin.ApiKey.Should().BeEmpty();
    }

    [Fact]
    public void PresetDefinitionSettings_Properties()
    {
        var preset = new PresetDefinitionSettings
        {
            Name = "TV → Plex",
            RenamePattern = "{SeriesName}/S{Season:D2}E{Episode:D2}.mkv",
            OutputFolder = @"C:\Media\TV",
            PostActions = new List<string> { "plex-refresh" }
        };

        preset.Name.Should().Be("TV → Plex");
        preset.PostActions.Should().Contain("plex-refresh");
    }

    [Fact]
    public void MultiEpisodeNamingStrategy_AllValues()
    {
        ((int)MultiEpisodeNamingStrategy.Plex).Should().Be(0);
        ((int)MultiEpisodeNamingStrategy.Jellyfin).Should().Be(1);
        ((int)MultiEpisodeNamingStrategy.Custom).Should().Be(2);
    }

    [Fact]
    public void PostProcessActionSettings_Properties()
    {
        var action = new PostProcessActionSettings
        {
            Name = "plex-refresh",
            Enabled = true,
            Config = null
        };
        action.Name.Should().Be("plex-refresh");
        action.Enabled.Should().BeTrue();
    }

    [Fact]
    public void LlmSettings_DefaultNone()
    {
        var settings = new AppSettings();
        settings.LlmSettings.Provider.Should().Be(LlmProviderType.None);
    }
}
