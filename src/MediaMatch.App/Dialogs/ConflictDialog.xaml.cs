using Microsoft.UI.Xaml.Controls;

namespace MediaMatch.App.Dialogs;

/// <summary>
/// ContentDialog for resolving file conflicts during rename operations.
/// </summary>
public sealed partial class ConflictDialog : ContentDialog
{
    public ConflictDialogViewModel ViewModel { get; }

    public ConflictDialog(ConflictDialogViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        PrimaryButtonClick += (_, _) =>
            ViewModel.Resolution = ConflictResolution.EditFileName;
        SecondaryButtonClick += (_, _) =>
            ViewModel.Resolution = ConflictResolution.ChooseAnotherFolder;
        CloseButtonClick += (_, _) =>
            ViewModel.Resolution = ConflictResolution.Skip;
    }
}
