using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FocusReturnUiRegressionTests
{
    [Fact]
    public void HomePage_MatchButtonAndCtrlM_DistinguishInvokerFromShortcutOrigin()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HomePage.xaml"));
        var xamlNamespace = XNamespace.Get(
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var matchButton = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "MatchPreviewButton");
        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");

        ((string?)matchButton.Attribute("Command")).Should().BeNull();
        ((string?)matchButton.Attribute("Click")).Should()
            .Be("MatchPreviewButton_Click");
        ((string?)matchButton.Attribute(xamlNamespace + "Name")).Should()
            .Be("MatchPreviewButton");
        ((string?)matchButton.Attribute("IsEnabled")).Should().Contain(
            "ViewModel.CanMatchFiles");
        AssertShortcut(xaml, "M");
        code.Should()
            .Match("*MatchPreviewButton_Click(*await RunMatchWithFocusReturnAsync();*")
            .And.Match("*case VirtualKey.M *await RunMatchWithFocusReturnAsync(isShortcut: true);*")
            .And.Match("*_focusReturn.Capture(MatchPreviewButton, isShortcut)*" +
                "!isShortcut ? null : request.Target switch*" +
                "DataContext: PairedReviewItemViewModel*new ReviewShortcutOrigin(*ReviewControlId(*" +
                "ViewModel.MatchCommand.ExecuteAsync(null);*await match;*" +
                "if (!isShortcut && ViewModel.LastCancelledMatchPath is { } path)*" +
                "pair.Key, path,*RestoreReviewFocus(request, affectedRow, shortcut);*")
            .And.Match("*ReferenceEquals(request.Target?.DataContext, affectedRow)*_focusReturn.Candidate(invoker)*FindActionableReviewControl(affectedRow)*")
            .And.Contain("FocusReturnPolicy.OrderReviewTargets(")
            .And.Contain("_focusReturn.Candidate(MatchPreviewButton)")
            .And.Contain("_focusReturn.Candidate(PairedReviewList)");
    }

    [Fact]
    public void HomePage_CtrlM_ResolvesTheCurrentRowAndControlOnlyInsideGuardedFocusReturn()
    {
        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Match("*_focusReturn.Queue(request,*if (!IsRenameModeActive)*" +
                "shortcut.ResolveRow(ViewModel.PairedReviewRows)*" +
                "FindActionableReviewControl(affectedRow, shortcut)*_focusReturn.Candidate(invoker)*")
            .And.Match("*PairedReviewList.ScrollIntoView(affectedRow)*PairedReviewList.UpdateLayout()*" +
                "ReferenceEquals(container.Content, affectedRow)*ReferenceEquals(child.DataContext, affectedRow)*" +
                "shortcut.MatchesControl(ReviewControlId(child))*_focusReturn.CanReceiveFocus(child)*");
    }

    [Fact]
    public void HomePage_RemovingTheFocusedCompanion_TracksOnlyItsOwnListDisplacement()
    {
        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should()
            .Match("*if (shortcut is { IsReviewOnly: true })*request.TryFollowRemoval = item*" +
                "PairedReviewList.IndexFromContainer(item) >= 0*shortcut.TryFollowRemoval(ViewModel.PairedReviewRows, next)*" +
                "ViewModel.MatchCommand.ExecuteAsync(null)*request.RecordRemovalFallback(*await match;*");
        Read("src/MediaMatch.App/Services/PageFocusReturn.cs").Should()
            .Match("*OnGettingFocus(*ReferenceEquals(args.OldFocusedElement, request.RemovalFallback ?? request.Target)*" +
                "request.RecordRemovalFallback(args.NewFocusedElement)*request.Policy.ObserveInput(isDialogInput: false);*")
            .And.Contain("ReferenceEquals(focused, request.RemovalFallback)");
    }

    [Theory]
    [InlineData("HomePage", "MatchPreviewButton", "AddFilesButton", "CommandBar")]
    [InlineData("HomePage", "UndoBatchButton", "OpenCompletedFolderButton", "StackPanel")]
    [InlineData("HistoryPage", "UndoSelectedSessionButton", "ExportHistoryButton", "CommandBar")]
    public void CommandDisplacement_NativeUiaTargetsShareTheCapturedActionGroup(
        string page, string invokerId, string displacedId, string group)
    {
        var xaml = XDocument.Parse(Read($"src/MediaMatch.App/Pages/{page}.xaml"));
        XElement ById(string id) => xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == id);

        var invoker = ById(invokerId);
        invoker.Parent!.Name.LocalName.Should().Be(group);
        ById(displacedId).Parent.Should().BeSameAs(invoker.Parent);
    }

    [Theory]
    [InlineData("ChooseMatchButton", "ChooseMatch_Click", "ChooseMatchCommand")]
    [InlineData("MatchByProviderIdButton", "MatchByProviderId_Click", "MatchByProviderIdCommand")]
    public void HomePage_ManualRecovery_ReturnsToInvokerOrItsCurrentRow(
        string id, string handler, string command)
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var button = xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == id);

        ((string?)button.Attribute("Click")).Should().Be(handler);
        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        code.Should()
            .Match($"*{handler}(*_focusReturn.Capture(button);*await ViewModel.{command}.ExecuteAsync(row);*RestoreReviewFocus(request, pair);*")
            .And.Contain("ReferenceEquals(request.Target?.DataContext, affectedRow)")
            .And.Contain("FindActionableReviewControl(affectedRow)");
    }

    [Fact]
    public void HomePage_UndoBatchAndCtrlZ_ObserveOneCommandCompletionAndReleaseItOnUnload()
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var undo = xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "UndoBatchButton");
        ((string?)undo.Attribute("Click")).Should().Be("UndoBatchButton_Click");
        ((string?)undo.Attribute("Command")).Should().Be("{x:Bind ViewModel.UndoLastCommand}");
        AssertShortcut(xaml, "Z");

        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        code.Should()
            .Match("*UndoBatchButton_Click(*_focusReturn.Capture(UndoBatchButton);*")
            .And.Match("*case VirtualKey.Z *_focusReturn.Capture(UndoBatchButton, isShortcut: true);*ViewModel.UndoLastCommand.Execute(null);*")
            .And.Match("*HomePage_Loaded(*UndoLastCommand.PropertyChanged += UndoLastCommand_PropertyChanged;*HomePage_Unloaded(*UndoLastCommand.PropertyChanged -= UndoLastCommand_PropertyChanged;*")
            .And.Match("*UndoLastCommand_PropertyChanged(*nameof(ViewModel.UndoLastCommand.IsRunning)*ViewModel.UndoLastCommand.IsRunning ||*return;*_pendingUndoFocus = null;*RestoreReviewFocus(request);*");
    }

    [Fact]
    public void HistoryPage_RevertCompletionTargetsOneAddressableResultToggle()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var toggle = xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == FocusReturnPolicy.HistoryResultAutomationId);
        var code = Read("src/MediaMatch.App/Pages/HistoryPage.xaml.cs");
        var viewModelCode = Read(
            "src/MediaMatch.App/ViewModels/HistoryViewModel.cs");

        var revert = xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "UndoSelectedSessionButton");
        ((string?)revert.Attribute("Click")).Should().Be("UndoSelectedSession_Click");
        toggle.Name.LocalName.Should().Be("ToggleButton");
        ((string?)toggle.Attribute("UseSystemFocusVisuals")).Should().Be("True");
        ((string?)toggle.Attribute("AutomationProperties.Name")).Should().Contain("ViewModel.LastUndoSummary");
        ((string?)toggle.Parent!.Attribute("Visibility")).Should().Contain("ViewModel.HasUndoResults");
        var details = toggle.ElementsAfterSelf().Single(element => element.Name.LocalName == "ListView");
        ((string?)details.Attribute("Visibility")).Should().Contain("HistoryRevertResultToggle.IsChecked");
        ((string?)details.Attribute("ItemsSource")).Should().Contain("ViewModel.LastUndoResults");
        code.Should().Contain(
                "ViewModel.RevertCompleted += ViewModel_RevertCompleted")
            .And.Contain("ViewModel.RevertCompleted -= ViewModel_RevertCompleted")
            .And.Match("*HistoryPage_Loaded(*_focusReturn.Capture();*await ViewModel.LoadHistoryCommand.ExecuteAsync(null);*_focusReturn.Queue(request, () => HistoryTargets(0, null, showResult: false));*")
            .And.Match("*_focusReturn.Capture(UndoSelectedSessionButton);*ViewModel.FilteredSessions.IndexOf(*await ViewModel.RevertSelectedCommand.ExecuteAsync(null);*")
            .And.Contain("CompleteRevertFocus(ViewModel.LastRevertSucceeded)")
            .And.Match("*finally*ReferenceEquals(_pendingRevert?.Request, request)*CompleteRevertFocus(showResult: false);*")
            .And.Contain("restoreCapturedElement: showResult")
            .And.Contain("priority: showResult ? DispatcherQueuePriority.Low : DispatcherQueuePriority.High")
            .And.Contain("FocusReturnPolicy.OrderHistoryTargets(")
            .And.Contain("_focusReturn.Candidate(ViewModel.HasUndoResults ? HistoryRevertResultToggle : null)")
            .And.Contain("ViewModel.IsEmpty ? EmptyHistoryRenameLink : HistorySearchBox")
            .And.Contain("_focusReturn.Candidate(capturedRevert)")
            .And.Contain("HistorySessionList.Items.Count")
            .And.NotContain("ViewModel.SearchText =");
        viewModelCode.Should().Contain("await LoadHistoryAsync();")
            .And.Contain("RevertCompleted?.Invoke(this, EventArgs.Empty);");
        viewModelCode.IndexOf(
                "await LoadHistoryAsync();",
                StringComparison.Ordinal)
            .Should().BeLessThan(viewModelCode.IndexOf(
                "RevertCompleted?.Invoke(this, EventArgs.Empty);",
                StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("src/MediaMatch.App/Pages/HomePage.xaml.cs")]
    [InlineData("src/MediaMatch.App/Pages/HistoryPage.xaml.cs")]
    public void Pages_OnlyRestoreThroughCurrentLoadedPage(string path)
    {
        Read(path).Should().Contain("_focusReturn.Capture(")
            .And.Contain("_focusReturn.Queue(")
            .And.Match("*Unloaded*_focusReturn.Cancel();*");
    }

    [Fact]
    public void FocusReturn_UsesRootScopedInputAndRejectsStaleOrDisconnectedRequests()
    {
        Read("src/MediaMatch.App/Services/PageFocusReturn.cs").Should()
            .Contain("PreviewKeyDown += OnPreviewKeyDown")
            .And.Contain("PreviewKeyDown -= OnPreviewKeyDown")
            .And.Contain("GettingFocus += OnGettingFocus")
            .And.Contain("GettingFocus -= OnGettingFocus")
            .And.Contain("Activated += OnWindowActivated")
            .And.Contain("Activated -= OnWindowActivated")
            .And.Match("*WindowActivationState.Deactivated*Cancel();*")
            .And.Contain("AddHandler(UIElement.PointerPressedEvent, _pointerPressed, handledEventsToo: true)")
            .And.Contain("RemoveHandler(UIElement.PointerPressedEvent, _pointerPressed)")
            .And.Contain("Policy.ObserveInput(App.MainWindow.HasOpenModalDialog())")
            .And.Match("*TryEnqueue(*!ReferenceEquals(request, _pending)*")
            .And.Contain("!_page.IsLoaded")
            .And.Contain("!ReferenceEquals(_page.Frame?.Content, _page)")
            .And.Contain("!ReferenceEquals(root.Content, request.Root)")
            .And.Contain("GetActionGroup(target)")
            .And.Contain("!isCaptured && IsCommandFallback(request, focused)")
            .And.Contain("parent is CommandBar or ListViewItem")
            .And.Contain("origin.Parent as StackPanel")
            .And.Contain("AncestorsAndSelf(focused).Contains(group)")
            .And.Contain("element is Page or Frame")
            .And.Contain("Visibility: Visibility.Collapsed")
            .And.NotContain("Task.Delay(");
    }

    [Fact]
    public void FocusReturn_FocusOnlyMovesAcrossTheFooter_ObserveTheWindowButReturnOnlyToThePage()
    {
        Read("src/MediaMatch.App/Services/PageFocusReturn.cs").Should()
            .Match("*OnGettingFocus(*IsUsableControlIn(args.OldFocusedElement, request.Root)*" +
                "IsUsableControlIn(args.NewFocusedElement, request.Root)*" +
                "!App.MainWindow.HasOpenModalDialog()*request.Policy.ObserveInput(isDialogInput: false);*")
            .And.Contain("CanReceiveFocus(Control? control) => IsUsableControlIn(control, _page);")
            .And.Match("*IsUsableControlIn(DependencyObject? element, UIElement scope)*" +
                "IsUsableFocusedElement(element)*AncestorsAndSelf(element)*" +
                "parent is not (TitleBar or ContentDialog)*.Contains(scope)*");
    }

    [Fact]
    public void FocusReturn_ResolvesUiaNameFallbackAndPreservesKeyboardVisuals()
    {
        Read("src/MediaMatch.App/Services/PageFocusReturn.cs").Should()
            .Contain("FocusManager.GetFocusedElement(root) as DependencyObject")
            .And.Match("*FocusReturnPolicy.ResolveFocusIdentity(*AutomationProperties.GetAutomationId(focused), GetElementName(focused)*")
            .And.Contain("FrameworkElement frameworkElement => frameworkElement.Name")
            .And.Contain("FocusReturnPolicy.IsUsableFocusedElement(")
            .And.Contain("FocusReturnPolicy.ResolveCandidateIdentity(")
            .And.Contain("FocusReturnPolicy.ResolveInvoker(")
            .And.Contain("isShortcut ? FocusState.Keyboard")
            .And.Contain("FocusState.Keyboard or FocusState.Pointer")
            .And.Match("*request.Policy.ShouldRestore(*target.Focus(request.State)*target.StartBringIntoView();*");
    }

    private static void AssertShortcut(XDocument xaml, string key)
    {
        var shortcut = xaml.Descendants().Single(element =>
            element.Name.LocalName == "KeyboardAccelerator" &&
            (string?)element.Attribute("Modifiers") == "Control" &&
            (string?)element.Attribute("Key") == key);
        ((string?)shortcut.Attribute("Invoked")).Should().Be("PageKeyboardAccelerator_Invoked");
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[]
                 {
                     Directory.GetCurrentDirectory(),
                     AppContext.BaseDirectory
                 })
        {
            for (var directory = new DirectoryInfo(start);
                 directory is not null;
                 directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                    return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the MediaMatch repository root.");
    }
}
