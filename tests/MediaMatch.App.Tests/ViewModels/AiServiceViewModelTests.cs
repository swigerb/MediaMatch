using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class AiServiceViewModelTests
{
    private readonly AppSettings _settings = new();
    private readonly Mock<ISettingsRepository> _repository = new();
    private readonly List<(string Message, SettingsStatusSeverity Severity)> _reports = [];
    private readonly AiServiceViewModel _service;

    public AiServiceViewModelTests()
    {
        _repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((update, _) => update(_settings))
            .Returns(Task.CompletedTask);
        _service = new AiServiceViewModel(
            _repository.Object, (message, severity) => _reports.Add((message, severity)));
    }

    [Fact]
    public void Load_Defaults_ShowsThatTheServiceIsOff()
    {
        _service.SaveCommand.CanExecute(null).Should().BeFalse();

        _service.Load(_settings.LlmSettings);

        _service.ServiceIndex.Should().Be(0);
        _service.Status.Should().Be("Off");
        _service.AskBeforeSending.Should().BeTrue();
        _service.SendsFileNames.Should().BeFalse();
        _service.SaveCommand.CanExecute(null).Should().BeFalse();
        _service.ClearCommand.CanExecute(null).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, false, "", "AI service")]
    [InlineData(1, true, "Paid", "AI service, Paid")]
    [InlineData(2, true, "Paid", "AI service, Paid")]
    [InlineData(3, true, "Free", "AI service, Free")]
    public void ServiceIndex_Change_ShowsTheCostOfTheChosenService(
        int service, bool hasCost, string label, string cardName)
    {
        _service.Load(_settings.LlmSettings);
        var changed = new List<string?>();
        _service.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _service.ServiceIndex = service;

        _service.HasCost.Should().Be(hasCost);
        _service.CostLabel.Should().Be(label);
        _service.CostDetails.Should().Be(hasCost ? _service.Cost!.Details : string.Empty);
        _service.CardName.Should().Be(cardName);
        if (service != 0)
            changed.Should().Contain([nameof(AiServiceViewModel.HasCost), nameof(AiServiceViewModel.CostLabel),
                nameof(AiServiceViewModel.CostDetails), nameof(AiServiceViewModel.CardName)]);
    }

    [Fact]
    public async Task Save_OpenAi_NeedsAKeyAndStillAsksBeforeSending()
    {
        _service.Load(_settings.LlmSettings);
        _service.ServiceIndex = 1;
        _service.IsOpenAi.Should().BeTrue();
        _service.SaveCommand.CanExecute(null).Should().BeFalse();
        _service.OpenAiKey = " sk-test ";
        _service.OpenAiModel = " ";

        await _service.SaveCommand.ExecuteAsync(null);

        _settings.LlmSettings.Provider.Should().Be(LlmProviderType.OpenAI);
        _settings.LlmSettings.OpenAiApiKey.Should().Be("sk-test");
        _settings.LlmSettings.OpenAiModel.Should().Be(LlmConfiguration.DefaultOpenAiModel);
        _settings.LlmSettings.AllowedDestination.Should().BeEmpty();
        _service.AskBeforeSending.Should().BeTrue();
        _service.SendsFileNames.Should().BeTrue();
        _service.SendingDescription.Should().Contain("api.openai.com");
        _reports.Should().Equal(("OpenAI saved.", SettingsStatusSeverity.Success));
    }

    [Fact]
    public async Task AskBeforeSending_Change_SavesOrWithdrawsTheConsent()
    {
        _settings.LlmSettings = new LlmConfiguration { Provider = LlmProviderType.OpenAI, OpenAiApiKey = "sk-test" };
        _service.Load(_settings.LlmSettings);

        _service.AskBeforeSending = false;
        await _service.ConsentSave;
        _settings.LlmSettings.AllowedDestination.Should().Be("OpenAI|api.openai.com");

        _service.AskBeforeSending = true;
        await _service.ConsentSave;
        _settings.LlmSettings.AllowedDestination.Should().BeEmpty();
    }

    [Theory]
    [InlineData(2, "http://example.openai.azure.com", "https://")]
    [InlineData(3, "localhost", "http://")]
    public void Address_InvalidForTheService_CannotBeSaved(int service, string address, string hint)
    {
        _service.Load(_settings.LlmSettings);
        _service.ServiceIndex = service;
        _service.AzureKey = "key";
        _service.AzureDeployment = "deployment";
        _service.AzureEndpoint = address;
        _service.OllamaEndpoint = address;

        _service.StatusTone.Should().Be(ProviderStatusTone.Critical);
        _service.Status.Should().Contain(hint);
        _service.SaveCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task Clear_RemovesKeysAndConsent()
    {
        _settings.LlmSettings = new LlmConfiguration
        {
            Provider = LlmProviderType.OpenAI,
            OpenAiApiKey = "sk-test",
            AzureOpenAiApiKey = "azure",
            AllowedDestination = "OpenAI|api.openai.com"
        };
        _service.Load(_settings.LlmSettings);

        await _service.ClearCommand.ExecuteAsync(null);

        _settings.LlmSettings.Should().BeEquivalentTo(new LlmConfiguration());
        _service.OpenAiKey.Should().BeEmpty();
        _service.Status.Should().Be("Off");
    }

    [Fact]
    public async Task Save_Failure_KeepsTheInputAndSaysSo()
    {
        _repository.Setup(repo => repo.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk"));
        _service.Load(_settings.LlmSettings);
        _service.ServiceIndex = 3;

        await _service.SaveCommand.ExecuteAsync(null);

        _service.ServiceIndex.Should().Be(3);
        _service.SaveCommand.CanExecute(null).Should().BeTrue();
        _reports.Should().ContainSingle().Which.Severity.Should().Be(SettingsStatusSeverity.Error);
    }
}
