using MediaMatch.Commands;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

#if MEDIAMATCH_UNO_LINUX
using MediaMatch.App.Linux.ViewModels;
namespace MediaMatch.App.Linux.Services;
#elif MEDIAMATCH_UNO_MACOS
using MediaMatch.App.macOS.ViewModels;
namespace MediaMatch.App.macOS.Services;
#else
using MediaMatch.App.ViewModels;
namespace MediaMatch.App.Services;
#endif

public sealed class NativeConsoleInteraction : ICommandInteraction
{
    private readonly DispatcherQueue _dispatcher;
#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
    private readonly Func<XamlRoot?> _getXamlRoot;
#else
    private readonly IDialogService _dialogService;
#endif

#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
    public NativeConsoleInteraction(
        DispatcherQueue dispatcher,
        Func<XamlRoot?> getXamlRoot)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(getXamlRoot);
        _dispatcher = dispatcher;
        _getXamlRoot = getXamlRoot;
    }
#else
    public NativeConsoleInteraction(
        DispatcherQueue dispatcher,
        IDialogService dialogService)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(dialogService);
        _dispatcher = dispatcher;
        _dialogService = dialogService;
    }

    public NativeConsoleInteraction(
        DispatcherQueue dispatcher,
        Func<XamlRoot?> getXamlRoot)
        : this(dispatcher, App.GetService<IDialogService>())
    {
        ArgumentNullException.ThrowIfNull(getXamlRoot);
    }
#endif

    public Task<bool> ConfirmAsync(
        string prompt,
        bool defaultValue = false,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(
            async () =>
            {
                var dialog = CreateDialog(
                    ConsoleInteractionPresentation.ConfirmationTitle(prompt),
                    prompt,
                    "Cancel");
                dialog.PrimaryButtonText = "Confirm";
                dialog.DefaultButton = defaultValue
                    ? ContentDialogButton.Primary
                    : ContentDialogButton.Close;
                using var cancellation = cancellationToken.Register(
                    () => _dispatcher.TryEnqueue(dialog.Hide));
                var result = await ShowDialogAsync(dialog);
                cancellationToken.ThrowIfCancellationRequested();
                return result == ContentDialogResult.Primary;
            },
            cancellationToken);

    public Task<string?> SelectAsync(
        string prompt,
        IReadOnlyList<CommandSelectionOption> options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0)
            return Task.FromResult<string?>(null);

        return InvokeAsync(
            async () =>
            {
                var choices = options
                    .Select(CommandCandidatePresentation.Display)
                    .ToArray();
                var list = new ListView
                {
                    ItemsSource = choices,
                    SelectionMode = ListViewSelectionMode.Single,
                    SelectedIndex = 0,
                    IsItemClickEnabled = false,
                    MinWidth = 440,
                    MaxHeight = 360
                };
                var content = new StackPanel { Spacing = 12 };
                content.Children.Add(new TextBlock
                {
                    Text = prompt,
                    TextWrapping = TextWrapping.Wrap
                });
                content.Children.Add(list);

                var dialog = CreateDialog("Select a match", null, "Cancel", content);
                dialog.PrimaryButtonText = "Select";
                dialog.DefaultButton = ContentDialogButton.Primary;
                using var cancellation = cancellationToken.Register(
                    () => _dispatcher.TryEnqueue(dialog.Hide));
                var result = await ShowDialogAsync(dialog);
                cancellationToken.ThrowIfCancellationRequested();
                return result == ContentDialogResult.Primary && list.SelectedIndex >= 0
                    ? options[list.SelectedIndex].Value
                    : null;
            },
            cancellationToken);
    }

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
        return await dialog.ShowAsync();
#else
        return await _dialogService.ShowAsync(dialog);
#endif
    }

    private ContentDialog CreateDialog(
        string title,
        string? prompt,
        string closeButtonText,
        object? content = null)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content ?? prompt,
            CloseButtonText = closeButtonText,
            IsPrimaryButtonEnabled = true
        };
#if MEDIAMATCH_UNO_LINUX || MEDIAMATCH_UNO_MACOS
        dialog.XamlRoot = _getXamlRoot()
            ?? throw new InvalidOperationException(
                "The command console cannot show an interaction without an active window.");
#endif
        return dialog;
    }

    private Task<T> InvokeAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        if (_dispatcher.HasThreadAccess)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return action();
        }

        cancellationToken.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<T>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    completion.SetResult(await action());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }))
        {
            completion.SetException(
                new InvalidOperationException("The console UI dispatcher is unavailable."));
        }

        return completion.Task;
    }
}
