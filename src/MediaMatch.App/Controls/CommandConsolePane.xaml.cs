using System.Collections.Specialized;
using System.ComponentModel;
using MediaMatch.App.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using UiDispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace MediaMatch.App.Controls;

public sealed partial class CommandConsolePane : UserControl
{
    private readonly NotifyCollectionChangedEventHandler _entriesChangedHandler;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private ScrollViewer? _outputScroller;
    private bool _followOutput = true;
    private bool _scrollToBottomPending;
    private bool _isDisposed;

    public event EventHandler? ToggleRequested;

    public CommandConsolePane()
    {
        ViewModel = new ConsoleViewModel(
            dispatcher: new DispatcherQueueConsoleUiDispatcher(
                UiDispatcherQueue.GetForCurrentThread()
                    ?? throw new InvalidOperationException("The console requires a UI dispatcher.")),
            clipboard: new NativeConsoleClipboard(),
            logger: App.GetService<ILogger<ConsoleViewModel>>());

        InitializeComponent();
        CommandInput.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(CommandInput_KeyDown),
            handledEventsToo: true);

        _entriesChangedHandler = (_, args) =>
        {
            if (args.Action != NotifyCollectionChangedAction.Reset)
                ScrollOutputToBottom();
        };
        _viewModelPropertyChangedHandler = ViewModel_PropertyChanged;

        Loaded += CommandConsolePane_Loaded;
        Unloaded += CommandConsolePane_Unloaded;
        OutputList.Loaded += OutputList_Loaded;
    }

    public ConsoleViewModel ViewModel { get; }

    public void SetExecutor(IConsoleCommandExecutor executor) =>
        ViewModel.SetExecutor(executor);

    public void FocusInput()
    {
        if (_isDisposed || !ViewModel.IsExpanded || Visibility != Visibility.Visible)
            return;

        CommandInput.Focus(FocusState.Programmatic);
        AttachOutputScroller();
    }

    private void CommandConsolePane_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.Entries.CollectionChanged -= _entriesChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.Entries.CollectionChanged += _entriesChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        _isDisposed = false;
        AttachOutputScroller();
    }

    private void CommandConsolePane_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.Entries.CollectionChanged -= _entriesChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        DetachOutputScroller();
        ViewModel.Dispose();
        _isDisposed = true;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ConsoleViewModel.IsExpanded))
            return;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed)
                return;

            if (ViewModel.IsExpanded)
            {
                FocusInput();
            }
            else
            {
                ConsoleToggleButton.Focus(FocusState.Programmatic);
            }
        });
    }

    private async void CommandInput_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Up)
        {
            args.Handled = ViewModel.NavigateHistoryPrevious();
            if (args.Handled)
                MoveCaretToEnd();
            return;
        }

        if (args.Key == VirtualKey.Down)
        {
            args.Handled = ViewModel.NavigateHistoryNext();
            if (args.Handled)
                MoveCaretToEnd();
            return;
        }

        if (args.Key == VirtualKey.Escape && ViewModel.CancelCommand.CanExecute(null))
        {
            ViewModel.CancelCommand.Execute(null);
            args.Handled = true;
            return;
        }

        if (args.Key != VirtualKey.Enter || !ViewModel.ExecuteCommand.CanExecute(null))
            return;

        args.Handled = true;
        await ViewModel.ExecuteCommand.ExecuteAsync(null);
    }

    private void CommandConsoleToggleAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void MoveCaretToEnd() =>
        CommandInput.Select(CommandInput.Text.Length, 0);

    private void OutputList_Loaded(object sender, RoutedEventArgs e) =>
        AttachOutputScroller();

    private void AttachOutputScroller()
    {
        if (OutputList is null)
            return;

        var scroller = FindDescendant<ScrollViewer>(OutputList);
        if (ReferenceEquals(scroller, _outputScroller))
            return;

        DetachOutputScroller();
        _outputScroller = scroller;
        if (_outputScroller is not null)
            _outputScroller.ViewChanged += OutputScroller_ViewChanged;
    }

    private void DetachOutputScroller()
    {
        if (_outputScroller is not null)
            _outputScroller.ViewChanged -= OutputScroller_ViewChanged;
        _outputScroller = null;
    }

    private void OutputScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroller || args.IsIntermediate)
            return;

        _followOutput =
            scroller.ScrollableHeight <= 0 ||
            scroller.VerticalOffset >= scroller.ScrollableHeight - 12;
    }

    private void ScrollOutputToBottom()
    {
        if (!_followOutput || _scrollToBottomPending)
            return;

        _scrollToBottomPending = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            _scrollToBottomPending = false;
            if (_isDisposed)
                return;

            AttachOutputScroller();
            _outputScroller?.ChangeView(
                horizontalOffset: null,
                verticalOffset: _outputScroller.ScrollableHeight,
                zoomFactor: null);
        }))
        {
            _scrollToBottomPending = false;
        }
    }

    private static T? FindDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                return match;

            var descendant = FindDescendant<T>(child);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }

    private sealed class DispatcherQueueConsoleUiDispatcher : IConsoleUiDispatcher
    {
        private readonly UiDispatcherQueue _dispatcher;

        public DispatcherQueueConsoleUiDispatcher(UiDispatcherQueue dispatcher) =>
            _dispatcher = dispatcher;

        public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
        {
            if (_dispatcher.HasThreadAccess)
            {
                cancellationToken.ThrowIfCancellationRequested();
                action();
                return Task.CompletedTask;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcher.TryEnqueue(() =>
                {
                    try
                    {
                        action();
                        completion.SetResult();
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

    private sealed class NativeConsoleClipboard : IConsoleClipboard
    {
        public Task SetTextAsync(string text)
        {
            var package = new DataPackage
            {
                RequestedOperation = DataPackageOperation.Copy
            };
            package.SetText(text);
            Clipboard.SetContent(package);
            return Task.CompletedTask;
        }
    }
}
