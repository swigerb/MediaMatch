using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaMatch.App.Services;

namespace MediaMatch.App.ViewModels;

/// <summary>The bar that offers new files from the watched folder on every page.</summary>
public sealed partial class WatchedFilesViewModel : ObservableObject
{
    private readonly FolderWatchService _service;
    private readonly HomeViewModel _home;
    private readonly INavigationService? _navigation;
    private Action<Action> _dispatch = update => update();
    private int _renamed;

    /// <summary>Initializes a new instance of the <see cref="WatchedFilesViewModel"/> class.</summary>
    public WatchedFilesViewModel(FolderWatchService service, HomeViewModel home, INavigationService? navigation = null)
    {
        _service = service;
        _home = home;
        _navigation = navigation;
    }

    /// <summary>Gets or sets a value indicating whether the bar is shown.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>Gets what the watched folder has for the user.</summary>
    [ObservableProperty]
    public partial string Message { get; private set; } = string.Empty;

    /// <summary>Gets the label of the button, which opens the review, or History after automatic renames.</summary>
    [ObservableProperty]
    public partial string ActionText { get; private set; } = UiText.Get("WatchedFilesReview");

    /// <summary>Starts following the watched folder.</summary>
    /// <param name="dispatch">Runs an update on the UI thread.</param>
    public void Follow(Action<Action> dispatch)
    {
        _dispatch = dispatch;
        _service.FilesInUse = GetFilesInUseAsync;
        _service.Changed += () => _dispatch(Refresh);
        _service.NewsArrived += news => _dispatch(() =>
        {
            _renamed += news.Renamed;
            Refresh();
        });
        Refresh();
    }

    /// <summary>Describes results in one or two sentences, for the bar and for notifications.</summary>
    internal static string Describe(int waiting, int renamed)
    {
        var parts = new List<string>(2);
        if (waiting > 0)
            parts.Add(waiting == 1
                ? UiText.Get("WatchedFilesWaitingOne")
                : UiText.Format("WatchedFilesWaitingMany", waiting));
        if (renamed > 0)
            parts.Add(renamed == 1
                ? UiText.Get("WatchedFilesRenamedOne")
                : UiText.Format("WatchedFilesRenamedMany", renamed));
        return string.Join(" ", parts);
    }

    private void Refresh()
    {
        var waiting = _service.Waiting.Count;
        // Keep the last text while the bar closes.
        if (waiting > 0 || _renamed > 0)
        {
            Message = Describe(waiting, _renamed);
            ActionText = UiText.Get(waiting > 0 ? "WatchedFilesReview" : "WatchedFilesHistory");
        }

        IsOpen = waiting > 0 || _renamed > 0;
    }

    /// <summary>Adds the waiting files to the Rename page, or opens History when only renames were reported.</summary>
    [RelayCommand]
    private async Task ActAsync()
    {
        var files = _service.Waiting;
        if (files.Count == 0)
        {
            _renamed = 0;
            _navigation?.NavigateTo("history");
            Refresh();
            return;
        }

        _navigation?.NavigateTo("home", "rename");
        if (!_home.CanAcceptDrop)
        {
            _home.ReportDropRefused();
            return;
        }

        // Take them off the list first: adding also matches them, which can take a while.
        _renamed = 0;
        _service.Acknowledge(files);
        await _home.AddDroppedPathsAsync(files.Select(file => file.Path));
    }

    /// <summary>Closes the bar. The files stay in the folder and aren't offered again unless they change.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        _renamed = 0;
        _service.Acknowledge(_service.Waiting);
        Refresh();
    }

    private Task<IReadOnlyCollection<string>> GetFilesInUseAsync()
    {
        var result = new TaskCompletionSource<IReadOnlyCollection<string>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatch(() => result.TrySetResult(_home.OriginalFiles.Select(file => file.FilePath).ToArray()));
        return result.Task;
    }
}
