using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Controls;

public sealed partial class ListPanel : UserControl
{
    public ListPanelViewModel ViewModel { get; private set; }
    private LiveRegionAnnouncementObserver? _validationObserver;

    public event Action<string>? InspectMediaInfoRequested;
    public event EventHandler<ListRenameHandoffEventArgs>? RenameHandoffRequested;

    public ListPanel()
    {
        ViewModel = new ListPanelViewModel();
        InitializeComponent();
        Loaded += (_, _) => _validationObserver?.Attach();
        Unloaded += (_, _) => _validationObserver?.Detach();
    }

    public void SetViewModel(ListPanelViewModel vm)
    {
        if (ViewModel is not null)
            ViewModel.RenameHandoffRequested -= OnRenameHandoffRequested;
        ViewModel = vm;
        Bindings.Update();
        ViewModel.RenameHandoffRequested += OnRenameHandoffRequested;
        _validationObserver?.Detach();
        _validationObserver = new(
            ViewModel,
            nameof(ListPanelViewModel.PatternValidationMessage),
            () => ViewModel.PatternValidationMessage,
            text => LiveRegionAnnouncer.Raise(ListValidationMessage, text));
        if (IsLoaded)
            _validationObserver.Attach();
    }

    public static bool Not(bool value) => !value;

    public static Visibility ErrorVisibility(string message) =>
        BoolToVisibility(!string.IsNullOrWhiteSpace(message));

    private void InsertToken_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { Tag: string token })
            return;

        var start = PatternBox.SelectionStart;
        var expression = $"{{{token}}}";
        PatternBox.SelectedText = expression;
        PatternBox.Select(start + expression.Length, 0);
        PatternBox.Focus(FocusState.Programmatic);
    }

    private void InspectMediaInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string { Length: > 0 } filePath })
            InspectMediaInfoRequested?.Invoke(filePath);
    }

    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    private void OnRenameHandoffRequested(
        object? sender,
        ListRenameHandoffEventArgs e) =>
        RenameHandoffRequested?.Invoke(this, e);
}
