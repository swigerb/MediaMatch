using MediaMatch.Commands;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;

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
                    ConsoleInteractionPresentation.Text("ConsoleCancel", "Cancel"));
                dialog.PrimaryButtonText = ConsoleInteractionPresentation.Text("ConsoleConfirm", "Confirm");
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
                var list = new ListView
                {
                    ItemsSource = options
                        .Select(CreateCandidateItem)
                        .ToArray(),
                    SelectionMode = ListViewSelectionMode.Single,
                    SelectedIndex = 0,
                    IsItemClickEnabled = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MaxHeight = 360
                };
                var content = new StackPanel { Spacing = 12 };
                content.Children.Add(new TextBlock
                {
                    Text = prompt,
                    TextWrapping = TextWrapping.Wrap
                });
                content.Children.Add(list);

                var dialog = CreateDialog(
                    ConsoleInteractionPresentation.Text("ConsoleSelectMatch", "Select a match"),
                    null, ConsoleInteractionPresentation.Text("ConsoleCancel", "Cancel"), content);
                dialog.PrimaryButtonText = ConsoleInteractionPresentation.Text("ConsoleSelect", "Select");
                dialog.DefaultButton = ContentDialogButton.Primary;
                var selectedByDoubleTap = false;
                list.DoubleTapped += (_, args) =>
                {
                    if (args.OriginalSource is DependencyObject source &&
                        TryFindContainer(list, source, out var container))
                    {
                        list.SelectedIndex = list.IndexFromContainer(container);
                        if (list.SelectedIndex < 0)
                            return;
                        selectedByDoubleTap = true;
                        dialog.Hide();
                    }
                };
                using var cancellation = cancellationToken.Register(
                    () => _dispatcher.TryEnqueue(dialog.Hide));
                var result = await ShowDialogAsync(dialog);
                cancellationToken.ThrowIfCancellationRequested();
                return (result == ContentDialogResult.Primary || selectedByDoubleTap) &&
                       list.SelectedIndex >= 0
                    ? options[list.SelectedIndex].Value
                    : null;
            },
            cancellationToken);
    }

    private static ListViewItem CreateCandidateItem(CommandSelectionOption option)
    {
        var thumbnail = new Grid
        {
            Width = 48,
            Height = 68
        };
        if (Uri.TryCreate(option.PosterUrl, UriKind.Absolute, out var posterUri))
        {
            var image = new Image
            {
                Source = new BitmapImage(posterUri),
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
            };
            var fallback = new FontIcon
            {
                Glyph = "\uE8B9",
                FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            image.ImageFailed += (_, _) =>
            {
                image.Visibility = Visibility.Collapsed;
                fallback.Visibility = Visibility.Visible;
            };
            thumbnail.Children.Add(image);
            thumbnail.Children.Add(fallback);
        }
        else
        {
            thumbnail.Children.Add(new FontIcon
            {
                Glyph = "\uE8B9",
                FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var text = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.Children.Add(new TextBlock
        {
            Text = option.Label,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(option.Detail))
        {
            text.Children.Add(new TextBlock
            {
                Text = option.Detail,
                TextWrapping = TextWrapping.Wrap
            });
        }

        var grid = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(4)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(thumbnail);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        AutomationProperties.SetName(
            grid,
            option.AccessibleName ?? CommandCandidatePresentation.Display(option));
        AutomationProperties.SetAutomationId(
            grid,
            $"ConsoleCandidate_{option.Value}");
        return new ListViewItem { Content = grid };
    }

    private static bool TryFindContainer(
        ListView list,
        DependencyObject source,
        out DependencyObject container)
    {
        for (var element = source; element is not null;
             element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is ListViewItem)
            {
                container = element;
                return true;
            }
        }

        container = null!;
        return false;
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
