using System.Runtime.InteropServices;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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

    public string? InvokingFilePath => ViewModel.InvokingFilePath;

    public ExpressionEditorDialog(
        IExpressionEngine expressionEngine,
        string? initialExpression = null,
        bool applyMode = false,
        string? initialCategory = null,
        string? invokingFilePath = null)
    {
        ViewModel = new ExpressionEditorViewModel(
            expressionEngine,
            applyMode,
            App.GetService<IRenamePreviewService>(),
            invokingFilePath);
        InitializeComponent();
        Closed += (_, _) => ViewModel.CancelPendingPreview();
        PrimaryButtonText = applyMode ? "Apply" : "Save to Settings…";
        SecondaryButtonText = applyMode ? string.Empty : "Copy Expression";
        IsPrimaryButtonEnabled = ViewModel.IsValid;
        IsSecondaryButtonEnabled = ViewModel.IsValid;
        PrimaryButtonClick += ExpressionEditorDialog_PrimaryButtonClick;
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
            DefaultButton = ContentDialogButton.Primary;
            ExpressionEditorHelpText.Text =
                "Build and preview a naming expression. Copy it anywhere, or save it to the selected Settings pattern.";
        }

        AutomationProperties.GetDescribedBy(ExpressionTextBox)
            .Add(ExpressionValidationMessage);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExpressionEditorViewModel.ValidationMessage))
                AnnounceValidationChange();
            if (e.PropertyName == nameof(ExpressionEditorViewModel.PreviewTargetStatus))
                AnnouncePreviewStatusChange();
        };

        if (initialCategory == ExpressionEditorViewModel.CategoryMovies)
            CategoryMovies.IsSelected = true;
        else if (initialCategory == ExpressionEditorViewModel.CategoryAnime)
            CategoryAnime.IsSelected = true;
        if (ViewModel.SelectedPreviewTarget == ExpressionEditorViewModel.PreviewTargetLoadedFile)
            LoadedFilePreviewTarget.IsSelected = true;
        else
            SyntheticPreviewTarget.IsSelected = true;
        PreviewTargetSelector.SelectionChanged +=
            PreviewTargetSelector_SelectionChanged;
        if (!string.IsNullOrEmpty(initialExpression))
            ViewModel.Expression = initialExpression;
    }

    private void AnnounceValidationChange() =>
        LiveRegionAnnouncer.Raise(
            ExpressionValidationMessage,
            ViewModel.ValidationMessage);

    private void AnnouncePreviewStatusChange() =>
        LiveRegionAnnouncer.Raise(
            ExpressionPreviewTargetStatus,
            ViewModel.PreviewTargetStatus);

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
        LiveRegionAnnouncer.Raise(
            ExpressionEditorHelpText,
            ExpressionEditorHelpText.Text);
    }

    private void ExpressionEditorDialog_PrimaryButtonClick(
        ContentDialog sender,
        ContentDialogButtonClickEventArgs args)
    {
        if (ViewModel.TryValidateForCommit())
            return;

        args.Cancel = true;
        AnnounceValidationChange();
        AnnouncePreviewStatusChange();
    }

    private void UsePatternButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string expression })
        {
            ViewModel.Expression = expression;
            ExpressionTextBox.Focus(FocusState.Programmatic);
            ExpressionTextBox.SelectionStart = ExpressionTextBox.Text.Length;
        }
    }

    private void CategorySelector_SelectionChanged(
        SelectorBar sender,
        SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string category })
            ViewModel.SelectedCategory = category;
    }

    private void TokenFilterSelector_SelectionChanged(
        SelectorBar sender,
        SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string filter })
            ViewModel.SelectedTokenFilter = filter;
    }

    private void PreviewTargetSelector_SelectionChanged(
        SelectorBar sender,
        SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is SelectorBarItem { Tag: string target })
            ViewModel.SelectedPreviewTarget = target;
    }

    // x:Bind helpers return validation indicators with theme-aware styles.
    public string ValidationGlyph(bool isValid) =>
        isValid ? "\uE73E" : "\uE711";

    public Style ValidationIconStyle(bool isValid) =>
        (Style)Resources[isValid ? "ValidIconStyle" : "InvalidIconStyle"];

    public Style ValidationMessageStyle(bool isValid) =>
        (Style)Resources[isValid ? "ValidMessageStyle" : "InvalidMessageStyle"];

    public Visibility BoolToVisibility(bool isVisible) =>
        isVisible ? Visibility.Visible : Visibility.Collapsed;
}
