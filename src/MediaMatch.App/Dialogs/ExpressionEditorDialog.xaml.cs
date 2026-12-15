using System.Runtime.InteropServices;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Expressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for testing and previewing expression format strings with live preview,
/// clickable examples, category selection, and token insertion. Embedded callers can
/// opt into an Apply action that returns the edited expression.
/// </summary>
public sealed partial class ExpressionEditorDialog : ContentDialog
{
    public ExpressionEditorViewModel ViewModel { get; }

    public string Expression => ViewModel.Expression;

    public ExpressionEditorDialog(
        IExpressionEngine expressionEngine,
        string? initialExpression = null,
        bool applyMode = false,
        string? initialCategory = null)
    {
        ViewModel = new ExpressionEditorViewModel(expressionEngine, applyMode);
        InitializeComponent();
        PrimaryButtonText = applyMode ? "Apply" : "Save to Settings…";
        SecondaryButtonText = applyMode ? string.Empty : "Copy Expression";
        IsPrimaryButtonEnabled = ViewModel.IsValid;
        IsSecondaryButtonEnabled = ViewModel.IsValid;
        SecondaryButtonClick += ExpressionEditorDialog_SecondaryButtonClick;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExpressionEditorViewModel.IsValid))
            {
                IsPrimaryButtonEnabled = ViewModel.IsValid;
                IsSecondaryButtonEnabled = ViewModel.IsValid;
            }
        };

        if (applyMode)
        {
            Title = "Edit Expression";
            CloseButtonText = "Cancel";
            DefaultButton = ContentDialogButton.Primary;
            ExpressionEditorHelpText.Text =
                "Choose a valid expression, then select Apply. Cancel leaves the original unchanged.";
            ExpressionEditorSaveDestination.Visibility = Visibility.Collapsed;
        }
        else
        {
            Title = "Expression Sandbox";
            ExpressionEditorHelpText.Text =
                "Build and preview a naming expression. Copy it anywhere, or save it to the selected Settings pattern.";
        }

        AutomationProperties.GetDescribedBy(ExpressionTextBox)
            .Add(ExpressionValidationMessage);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExpressionEditorViewModel.ValidationMessage))
                AnnounceValidationChange();
        };

        if (initialCategory == ExpressionEditorViewModel.CategoryMovies)
            CategoryMoviesRadio.IsChecked = true;
        else if (initialCategory == ExpressionEditorViewModel.CategoryAnime)
            CategoryAnimeRadio.IsChecked = true;
        if (!string.IsNullOrEmpty(initialExpression))
            ViewModel.Expression = initialExpression;
    }

    // Deferred so x:Bind has already pushed the new text/name before screen readers read the live region.
    private void AnnounceValidationChange() =>
        DispatcherQueue.TryEnqueue(() =>
            FrameworkElementAutomationPeer.FromElement(ExpressionValidationMessage)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));

    private void TokenButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string token)
        {
            ViewModel.InsertTokenCommand.Execute(token);

            ExpressionTextBox.Focus(FocusState.Programmatic);
            ExpressionTextBox.SelectionStart = ViewModel.CursorPosition;
            ExpressionTextBox.SelectionLength = ViewModel.SelectionLength;
        }
    }

    private void ExpressionTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox textBox)
        {
            ViewModel.CursorPosition = textBox.SelectionStart;
            ViewModel.SelectionLength = textBox.SelectionLength;
        }
    }

    private void ExpressionEditorDialog_SecondaryButtonClick(
        ContentDialog sender,
        ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (!ViewModel.TryGetCopyText(out var expression))
            return;

        var package = new DataPackage
        {
            RequestedOperation = DataPackageOperation.Copy
        };
        package.SetText(expression);
        try
        {
            Clipboard.SetContent(package);
            ExpressionEditorHelpText.Text = "Expression copied to the clipboard.";
        }
        catch (COMException)
        {
            ExpressionEditorHelpText.Text = "Could not copy the expression. Check the clipboard and try again.";
        }
        FrameworkElementAutomationPeer.FromElement(ExpressionEditorHelpText)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ExamplesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView list && list.SelectedItem is ExpressionExample example)
        {
            ViewModel.Expression = example.Expression;
            // Allow the same example to be re-clicked later.
            list.SelectedItem = null;
        }
    }

    private void CategoryRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string category)
            ViewModel.SelectedCategory = category;
    }

    private void TokenFilterRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string filter)
            ViewModel.SelectedTokenFilter = filter;
    }

    // x:Bind helpers — return validation indicator glyph and theme-aware style
    public string ValidationGlyph(bool isValid) =>
        isValid ? "\uE73E" : "\uE711";

    public Style ValidationIconStyle(bool isValid) =>
        (Style)Resources[isValid ? "ValidIconStyle" : "InvalidIconStyle"];

    public Style ValidationMessageStyle(bool isValid) =>
        (Style)Resources[isValid ? "ValidMessageStyle" : "InvalidMessageStyle"];
}
