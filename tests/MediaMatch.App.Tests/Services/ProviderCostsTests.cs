using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.Services;

public sealed class ProviderCostsTests
{
    [Fact]
    public void All_EveryProvider_CarriesTheCostItsOfficialTermsGive()
    {
        // See the remarks on ProviderCosts for the pages these were checked against.
        ProviderCosts.All.Select(cost => (cost.Provider, cost.Kind)).Should().Equal(
            ("Local Offline Index", ProviderCostKind.Free),
            ("TMDB", ProviderCostKind.Free),
            ("OMDb", ProviderCostKind.Free),
            ("TVDB", ProviderCostKind.Free),
            ("OpenSubtitles", ProviderCostKind.Free),
            ("AcoustID", ProviderCostKind.Free),
            ("OpenAI", ProviderCostKind.Paid),
            ("Azure OpenAI", ProviderCostKind.Paid),
            ("Ollama", ProviderCostKind.Free));
    }

    [Theory]
    [InlineData(ProviderCostKind.Free, "Free")]
    [InlineData(ProviderCostKind.Paid, "Paid")]
    public void Label_Kind_UsesTheWordTheHelpPageNames(ProviderCostKind kind, string expected)
    {
        new ProviderCost("TMDB", kind, "SettingsPageSettingsTmdbProviderCost").Label.Should().Be(expected);
    }

    [Fact]
    public void AccessibleName_IncludesProviderAndCost()
    {
        ProviderCosts.Omdb.AccessibleName.Should().Be("OMDb, Free");
    }

    [Fact]
    public void Name_RowWithATranslatedName_UsesTheShownHeading()
    {
        ProviderCosts.AcoustId.Name.Should().Be("AcoustID key");
        ProviderCosts.AcoustId.AccessibleName.Should().Be("AcoustID key, Free");
        ProviderCosts.LocalOfflineIndex.AccessibleName.Should().Be("Local Offline Index, Free");
    }

    [Fact]
    public void Details_EveryProvider_DescribesItsLimits()
    {
        ProviderCosts.LocalOfflineIndex.Details.Should().Contain("non-commercial");
        ProviderCosts.Tmdb.Details.Should().Contain("non-commercial");
        ProviderCosts.Omdb.Details.Should().Contain("1,000 requests a day");
        ProviderCosts.Tvdb.Details.Should().Contain("$50,000").And.Contain("PIN");
        ProviderCosts.OpenSubtitles.Details.Should().Contain("5 downloads a day").And.NotContain("VIP");
        ProviderCosts.AcoustId.Details.Should().Contain("non-commercial");
        ProviderCosts.OpenAi.Details.Should().Contain("charges");
        ProviderCosts.AzureOpenAi.Details.Should().Contain("charges");
        ProviderCosts.Ollama.Details.Should().Contain("Free");
    }
}
