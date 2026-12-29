using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;

namespace MediaMatch.App.ViewModels;

/// <summary>Edits, tests and saves the connection to one media server on the Settings page.</summary>
public sealed partial class MediaServerConnectionViewModel : ObservableObject
{
    private readonly MediaServerKind _server;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IMediaServerConnectionTester? _tester;
    private readonly Action<string, SettingsStatusSeverity> _report;
    private string _savedAddress = string.Empty;
    private string _savedCredential = string.Empty;
    private bool _isLoaded;
    private int _testVersion;

    /// <summary>Initializes a new instance of the <see cref="MediaServerConnectionViewModel"/> class.</summary>
    /// <param name="server">The media server this connection is for.</param>
    /// <param name="settingsRepository">Saves the address, and the credential in encrypted storage.</param>
    /// <param name="tester">Tests the typed values.</param>
    /// <param name="report">Shows the result of a save on the page.</param>
    public MediaServerConnectionViewModel(
        MediaServerKind server,
        ISettingsRepository settingsRepository,
        IMediaServerConnectionTester? tester,
        Action<string, SettingsStatusSeverity> report)
    {
        _server = server;
        _settingsRepository = settingsRepository;
        _tester = tester;
        _report = report;
    }

    /// <summary>Gets or sets the server address as typed.</summary>
    [ObservableProperty]
    public partial string Address { get; set; } = string.Empty;

    /// <summary>Gets or sets the Plex token or Jellyfin API key.</summary>
    [ObservableProperty]
    public partial string Credential { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a save or clear is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(SaveCommand), nameof(ClearCommand))]
    public partial bool IsSaving { get; set; }

    /// <summary>Gets the result of the last test of the typed values.</summary>
    [ObservableProperty]
    public partial string TestStatus { get; private set; } = string.Empty;

    /// <summary>Gets the tone of <see cref="TestStatus"/>.</summary>
    [ObservableProperty]
    public partial ProviderStatusTone TestTone { get; private set; }

    /// <summary>Gets whether the typed values are saved.</summary>
    public string Status => StatusTone switch
    {
        ProviderStatusTone.Critical => UiText.Get("ConfigServerAddressInvalid"),
        ProviderStatusTone.Success => UiText.Get("ConfigConfigured"),
        ProviderStatusTone.Attention => UiText.Get("ConfigUnsaved"),
        _ => UiText.Get("ConfigOptional")
    };

    /// <summary>Gets the tone of <see cref="Status"/>.</summary>
    public ProviderStatusTone StatusTone
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Address) && !MediaServerAddress.TryNormalize(Address, out _))
                return ProviderStatusTone.Critical;
            if (IsChanged)
                return ProviderStatusTone.Attention;
            return HasBoth ? ProviderStatusTone.Success : ProviderStatusTone.Neutral;
        }
    }

    private bool HasBoth => !string.IsNullOrWhiteSpace(Address) && !string.IsNullOrWhiteSpace(Credential);

    private bool IsChanged => Address.Trim() != _savedAddress || Credential.Trim() != _savedCredential;

    private bool HasSaved => _savedAddress.Length > 0 || _savedCredential.Length > 0;

    private bool CanTest => !IsSaving && HasBoth;

    private bool CanSave =>
        _isLoaded && !IsSaving && HasBoth && IsChanged && MediaServerAddress.TryNormalize(Address, out _);

    private bool CanClear =>
        _isLoaded && !IsSaving && (HasSaved || Address.Length > 0 || Credential.Length > 0);

    /// <summary>Shows the saved connection. Until this is called, nothing can be saved or cleared.</summary>
    public void Load(string address, string credential)
    {
        _isLoaded = true;
        SetSaved(address, credential);
        Address = _savedAddress;
        Credential = _savedCredential;
        ResetTest();
        NotifyStateChanged();
    }

    partial void OnAddressChanged(string value) => OnInputChanged();

    partial void OnCredentialChanged(string value) => OnInputChanged();

    private void OnInputChanged()
    {
        ResetTest();
        NotifyStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        if (!MediaServerAddress.TryNormalize(Address, out var address))
        {
            SetTest(MediaServerText.Describe(_server, new(MediaServerProblem.InvalidAddress)), ProviderStatusTone.Critical);
            return;
        }

        var version = ++_testVersion;
        SetTest(UiText.Get("ConfigTesting"), ProviderStatusTone.Busy);
        MediaServerFailure? failure;
        try
        {
            failure = _tester is null
                ? new MediaServerFailure(MediaServerProblem.Unreachable)
                : await _tester.TestAsync(_server, address, Credential.Trim());
        }
        catch (Exception)
        {
            failure = new MediaServerFailure(MediaServerProblem.Unreachable);
        }

        // The values were edited while the server was answering.
        if (version != _testVersion)
            return;

        if (failure is null)
        {
            SetTest(UiText.Get("MediaServerConnected"), ProviderStatusTone.Success);
            return;
        }

        SetTest(
            MediaServerText.Describe(_server, failure),
            failure.Problem is MediaServerProblem.InvalidAddress or
                MediaServerProblem.InvalidCredential or
                MediaServerProblem.SignInRefused
                ? ProviderStatusTone.Critical
                : ProviderStatusTone.Caution);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!MediaServerAddress.TryNormalize(Address, out var address))
            return;

        var typedAddress = Address;
        var credential = Credential.Trim();
        if (!await PersistAsync(address, credential, "ConfigCredentialsFailed"))
            return;

        if (Address == typedAddress && Credential.Trim() == credential)
        {
            // The values stay the same apart from spelling, so a finished or running test still counts.
            var (testVersion, testStatus, testTone) = (_testVersion, TestStatus, TestTone);
            Address = address;
            Credential = credential;
            _testVersion = testVersion;
            SetTest(testStatus, testTone);
        }

        _report(UiText.Format("ConfigProviderSaved", _server), SettingsStatusSeverity.Success);
    }

    [RelayCommand(CanExecute = nameof(CanClear))]
    private async Task ClearAsync()
    {
        var hadSaved = HasSaved;
        if (hadSaved && !await PersistAsync(string.Empty, string.Empty, "ConfigClearFailed"))
            return;

        Address = string.Empty;
        Credential = string.Empty;
        _report(
            UiText.Format(hadSaved ? "ConfigCredentialsCleared" : "ConfigUnsavedCleared", _server),
            hadSaved ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Informational);
    }

    private async Task<bool> PersistAsync(string address, string credential, string failureKey)
    {
        IsSaving = true;
        try
        {
            await _settingsRepository.UpdateAsync(settings => Apply(settings, address, credential));
            SetSaved(address, credential);
            return true;
        }
        catch (Exception)
        {
            _report(UiText.Format(failureKey, _server), SettingsStatusSeverity.Error);
            return false;
        }
        finally
        {
            IsSaving = false;
            NotifyStateChanged();
        }
    }

    private void Apply(AppSettings settings, string address, string credential)
    {
        if (_server == MediaServerKind.Jellyfin)
        {
            settings.Jellyfin.Url = address;
            settings.Jellyfin.ApiKey = credential;
            return;
        }

        // Library numbers belong to one server, and only the command line can set them.
        if (!MediaServerAddress.TryNormalize(settings.Plex.Url, out var previous) || previous != address)
            settings.Plex.LibrarySectionIds = [];
        settings.Plex.Url = address;
        settings.Plex.Token = credential;
    }

    private void SetSaved(string address, string credential)
    {
        _savedAddress = address.Trim();
        _savedCredential = credential.Trim();
    }

    private void ResetTest()
    {
        _testVersion++;
        SetTest(string.Empty, ProviderStatusTone.None);
    }

    private void SetTest(string status, ProviderStatusTone tone)
    {
        TestTone = tone;
        TestStatus = status;
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusTone));
        TestCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
    }
}
