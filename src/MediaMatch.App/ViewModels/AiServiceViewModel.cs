using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;

namespace MediaMatch.App.ViewModels;

/// <summary>Edits and saves the AI service that suggests matches, and the consent to use it.</summary>
public sealed partial class AiServiceViewModel : ObservableObject
{
    private readonly ISettingsRepository _settingsRepository;
    private readonly Action<string, SettingsStatusSeverity> _report;
    private LlmConfiguration _saved = new();
    private bool _isLoaded;
    private bool _isShowingSaved;

    /// <summary>Initializes a new instance of the <see cref="AiServiceViewModel"/> class.</summary>
    /// <param name="settingsRepository">Saves the settings, and the keys in encrypted storage.</param>
    /// <param name="report">Shows the result of a save on the page.</param>
    public AiServiceViewModel(
        ISettingsRepository settingsRepository,
        Action<string, SettingsStatusSeverity> report)
    {
        _settingsRepository = settingsRepository;
        _report = report;
    }

    /// <summary>Gets the choices, in the order of <see cref="LlmProviderType"/>.</summary>
    public string[] ServiceLabels { get; } =
        [UiText.Get("AiServiceOff"), "OpenAI", "Azure OpenAI", "Ollama"];

    /// <summary>Gets or sets the chosen service as an index into <see cref="ServiceLabels"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpenAi), nameof(IsAzure), nameof(IsOllama))]
    [NotifyPropertyChangedFor(nameof(Cost), nameof(HasCost), nameof(CostLabel), nameof(CostDetails), nameof(CardName))]
    public partial int ServiceIndex { get; set; }

    /// <summary>Gets or sets the OpenAI API key.</summary>
    [ObservableProperty]
    public partial string OpenAiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the OpenAI model.</summary>
    [ObservableProperty]
    public partial string OpenAiModel { get; set; } = string.Empty;

    /// <summary>Gets or sets the address of the Azure OpenAI resource.</summary>
    [ObservableProperty]
    public partial string AzureEndpoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the key of the Azure OpenAI resource.</summary>
    [ObservableProperty]
    public partial string AzureKey { get; set; } = string.Empty;

    /// <summary>Gets or sets the name of the Azure OpenAI deployment.</summary>
    [ObservableProperty]
    public partial string AzureDeployment { get; set; } = string.Empty;

    /// <summary>Gets or sets the address of Ollama.</summary>
    [ObservableProperty]
    public partial string OllamaEndpoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the Ollama model.</summary>
    [ObservableProperty]
    public partial string OllamaModel { get; set; } = string.Empty;

    /// <summary>Gets or sets whether each file name needs the user's approval before it is sent.</summary>
    [ObservableProperty]
    public partial bool AskBeforeSending { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a save is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(ClearCommand))]
    public partial bool IsSaving { get; set; }

    /// <summary>Gets whether the OpenAI fields are shown.</summary>
    public bool IsOpenAi => Service == LlmProviderType.OpenAI;

    /// <summary>Gets whether the Azure OpenAI fields are shown.</summary>
    public bool IsAzure => Service == LlmProviderType.AzureOpenAI;

    /// <summary>Gets whether the Ollama fields are shown.</summary>
    public bool IsOllama => Service == LlmProviderType.Ollama;

    /// <summary>Gets what the chosen service costs, or null when AI suggestions are off.</summary>
    public ProviderCost? Cost => Service switch
    {
        LlmProviderType.OpenAI => ProviderCosts.OpenAi,
        LlmProviderType.AzureOpenAI => ProviderCosts.AzureOpenAi,
        LlmProviderType.Ollama => ProviderCosts.Ollama,
        _ => null
    };

    /// <summary>Gets whether the cost badge is shown.</summary>
    public bool HasCost => Cost is not null;

    /// <summary>Gets the text of the cost badge.</summary>
    public string CostLabel => Cost?.Label ?? string.Empty;

    /// <summary>Gets the tooltip of the cost badge.</summary>
    public string CostDetails => Cost?.Details ?? string.Empty;

    /// <summary>Gets the name of the card, with the cost of the chosen service.</summary>
    public string CardName => Cost is { } cost
        ? UiText.Format("SettingsProviderCostAccessibleName", Title, cost.Label)
        : Title;

    /// <summary>Gets the heading of the card.</summary>
    public string Title { get; } = UiText.Get("SettingsPageAiServiceName");

    /// <summary>Gets whether the saved service is on another computer, so that consent matters.</summary>
    public bool SendsFileNames => _saved.GetDestination() is { LeavesComputer: true };

    /// <summary>Gets who receives file names with the saved settings.</summary>
    public string SendingDescription => _saved.GetDestination() is { LeavesComputer: true } destination
        ? UiText.Format("AiServiceSends", destination.ServiceName, destination.Host)
        : string.Empty;

    /// <summary>Gets whether the shown settings are complete and saved.</summary>
    public string Status => StatusTone switch
    {
        ProviderStatusTone.Critical => UiText.Get(IsAzure ? "AiServiceHttpsAddress" : "AiServiceAddress"),
        ProviderStatusTone.Success => UiText.Get("ConfigConfigured"),
        ProviderStatusTone.Attention => UiText.Get("ConfigUnsaved"),
        _ => UiText.Get("AiServiceOff")
    };

    /// <summary>Gets the tone of <see cref="Status"/>.</summary>
    public ProviderStatusTone StatusTone
    {
        get
        {
            if (IsAzure && IsRejected(AzureEndpoint, requireHttps: true) ||
                IsOllama && IsRejected(OllamaEndpoint, requireHttps: false))
            {
                return ProviderStatusTone.Critical;
            }

            if (IsChanged)
                return ProviderStatusTone.Attention;
            return Service == LlmProviderType.None ? ProviderStatusTone.Neutral : ProviderStatusTone.Success;
        }
    }

    private LlmProviderType Service => (LlmProviderType)Math.Max(ServiceIndex, 0);

    private bool IsChanged => _isLoaded && !IsSame(Read(), _saved);

    private bool CanSave =>
        !IsSaving && IsChanged && (Service == LlmProviderType.None || Read().GetDestination() is not null);

    private bool CanClear => _isLoaded && !IsSaving && !IsSame(Read(), new LlmConfiguration());

    /// <summary>Shows the saved settings. Until this is called, nothing can be saved or cleared.</summary>
    public void Load(LlmConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _isLoaded = true;
        _saved = configuration;
        _isShowingSaved = true;
        ServiceIndex = (int)configuration.Provider;
        OpenAiKey = configuration.OpenAiApiKey;
        OpenAiModel = configuration.OpenAiModel;
        AzureEndpoint = configuration.AzureOpenAiEndpoint;
        AzureKey = configuration.AzureOpenAiApiKey;
        AzureDeployment = configuration.AzureOpenAiDeployment;
        OllamaEndpoint = configuration.OllamaEndpoint;
        OllamaModel = configuration.OllamaModel;
        AskBeforeSending = configuration.GetDestination() is not { } destination || !configuration.Allows(destination);
        _isShowingSaved = false;
        NotifyStateChanged();
    }

    partial void OnServiceIndexChanged(int value) => NotifyStateChanged();

    partial void OnOpenAiKeyChanged(string value) => NotifyStateChanged();

    partial void OnOpenAiModelChanged(string value) => NotifyStateChanged();

    partial void OnAzureEndpointChanged(string value) => NotifyStateChanged();

    partial void OnAzureKeyChanged(string value) => NotifyStateChanged();

    partial void OnAzureDeploymentChanged(string value) => NotifyStateChanged();

    partial void OnOllamaEndpointChanged(string value) => NotifyStateChanged();

    partial void OnOllamaModelChanged(string value) => NotifyStateChanged();

    partial void OnAskBeforeSendingChanged(bool value)
    {
        if (!_isShowingSaved && _saved.GetDestination() is { LeavesComputer: true } destination)
            ConsentSave = SaveConsentAsync(destination, value);
    }

    /// <summary>Gets the save that follows a change of <see cref="AskBeforeSending"/>.</summary>
    internal Task ConsentSave { get; private set; } = Task.CompletedTask;

    private async Task SaveConsentAsync(LlmDestination destination, bool ask)
    {
        var allowed = ask ? string.Empty : destination.ConsentKey;
        try
        {
            await _settingsRepository.UpdateAsync(settings => settings.LlmSettings.AllowedDestination = allowed);
            _saved.AllowedDestination = allowed;
            _report(
                UiText.Format(ask ? "AiServiceAsks" : "AiServiceDoesNotAsk", destination.ServiceName),
                SettingsStatusSeverity.Success);
        }
        catch (Exception)
        {
            _isShowingSaved = true;
            AskBeforeSending = !_saved.Allows(destination);
            _isShowingSaved = false;
            _report(UiText.Get("AiServiceSaveFailed"), SettingsStatusSeverity.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var configuration = Read();
        if (await PersistAsync(configuration))
        {
            _report(
                configuration.Provider == LlmProviderType.None
                    ? UiText.Get("AiServiceTurnedOff")
                    : UiText.Format("ConfigProviderSaved", ServiceLabels[(int)configuration.Provider]),
                SettingsStatusSeverity.Success);
        }
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private async Task ClearAsync()
    {
        if (await PersistAsync(new LlmConfiguration()))
            _report(UiText.Get("AiServiceCleared"), SettingsStatusSeverity.Success);
    }

    private async Task<bool> PersistAsync(LlmConfiguration configuration)
    {
        IsSaving = true;
        try
        {
            await _settingsRepository.UpdateAsync(settings => settings.LlmSettings = Copy(configuration));
            Load(configuration);
            return true;
        }
        catch (Exception)
        {
            _report(UiText.Get("AiServiceSaveFailed"), SettingsStatusSeverity.Error);
            return false;
        }
        finally
        {
            IsSaving = false;
            NotifyStateChanged();
        }
    }

    private LlmConfiguration Read() => new()
    {
        Provider = Service,
        OpenAiApiKey = OpenAiKey.Trim(),
        OpenAiModel = OrDefault(OpenAiModel, LlmConfiguration.DefaultOpenAiModel),
        AzureOpenAiEndpoint = AzureEndpoint.Trim(),
        AzureOpenAiApiKey = AzureKey.Trim(),
        AzureOpenAiDeployment = AzureDeployment.Trim(),
        OllamaEndpoint = OrDefault(OllamaEndpoint, LlmConfiguration.DefaultOllamaEndpoint),
        OllamaModel = OrDefault(OllamaModel, LlmConfiguration.DefaultOllamaModel),
        AllowedDestination = _saved.AllowedDestination
    };

    private static LlmConfiguration Copy(LlmConfiguration source) => new()
    {
        Provider = source.Provider,
        OpenAiApiKey = source.OpenAiApiKey,
        OpenAiModel = source.OpenAiModel,
        AzureOpenAiEndpoint = source.AzureOpenAiEndpoint,
        AzureOpenAiApiKey = source.AzureOpenAiApiKey,
        AzureOpenAiDeployment = source.AzureOpenAiDeployment,
        OllamaEndpoint = source.OllamaEndpoint,
        OllamaModel = source.OllamaModel,
        AllowedDestination = source.AllowedDestination
    };

    private static bool IsSame(LlmConfiguration left, LlmConfiguration right) =>
        left.Provider == right.Provider &&
        left.OpenAiApiKey == right.OpenAiApiKey &&
        left.OpenAiModel == right.OpenAiModel &&
        left.AzureOpenAiEndpoint == right.AzureOpenAiEndpoint &&
        left.AzureOpenAiApiKey == right.AzureOpenAiApiKey &&
        left.AzureOpenAiDeployment == right.AzureOpenAiDeployment &&
        left.OllamaEndpoint == right.OllamaEndpoint &&
        left.OllamaModel == right.OllamaModel;

    private static string OrDefault(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static bool IsRejected(string address, bool requireHttps) =>
        !string.IsNullOrWhiteSpace(address) &&
        !LlmConfiguration.TryParseAddress(address, requireHttps, out _);

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusTone));
        OnPropertyChanged(nameof(SendsFileNames));
        OnPropertyChanged(nameof(SendingDescription));
        SaveCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }
}
