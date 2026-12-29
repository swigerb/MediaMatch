using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Enums;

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
        matchButton.Name.LocalName.Should().Be("SplitButton");
        ((string?)matchButton.Attribute("IsEnabled")).Should().Be("{x:Bind ViewModel.CanEditInput, Mode=OneWay}",
            "the flyout remains usable before files are loaded but not during Apply");
        matchButton.Descendants().Should().Contain(element =>
            (string?)element.Attribute("Command") == "{x:Bind ViewModel.MatchWithDatasourceCommand}");
        AssertShortcut(xaml, "M");
        code.Should()
            .Match("*MatchPreviewButton_Click(*await RunMatchWithFocusReturnAsync();*")
            .And.Match("*case VirtualKey.M *await RunMatchWithFocusReturnAsync(isShortcut: true);*")
            .And.Match("*if (!ViewModel.MatchCommand.CanExecute(null))*ViewModel.StatusMessage = ViewModel.WorkflowGuidance;*" +
                "return;*_focusReturn.Capture(MatchPreviewButton, isShortcut)*" +
                "!isShortcut ? null : request.Target switch*" +
                "DataContext: PairedReviewItemViewModel*new ReviewShortcutOrigin(*ReviewControlId(*" +
                "ViewModel.MatchCommand.ExecuteAsync(null);*await match;*" +
                "RestoreReviewFocus(request, shortcut: shortcut,*cancelledPath: isShortcut ? null : ViewModel.LastCancelledMatchPath);*")
            .And.Match("*_focusReturn.Queue(request,*if (!IsRenameModeActive)*" +
                "ReviewShortcutOrigin.FindByCurrentPath(*ViewModel.PairedReviewRows.Where(pair => pair.CanChooseMatch), cancelledPath)*")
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
                "FindActionableReviewControl(affectedRow, shortcut)*_focusReturn.Candidate(invoker)*" +
                "FindActionableReviewControl(affectedRow)*_focusReturn.Candidate(MatchPreviewButton)*")
            .And.Match("*PairedReviewList.ScrollIntoView(affectedRow)*PairedReviewList.UpdateLayout()*" +
                "ReferenceEquals(container.Content, affectedRow)*ReferenceEquals(child.DataContext, affectedRow)*" +
                "shortcut.MatchesControl(ReviewControlId(child))*" +
                "FocusReturnPolicy.IsReviewFallback(affectedRow, AutomationProperties.GetAutomationId(child))*" +
                "_focusReturn.CanReceiveFocus(child)*");
    }

    [Fact]
    public void HomePage_CtrlM_ConflictFallbackOffersOnlyReversibleEditorsInTabOrder()
    {
        var row = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml")).Descendants()
            .Single(element => (string?)element.Attribute("AutomationProperties.AutomationId") == "PairedReviewRow");
        var conflict = new PairedReviewItemViewModel(null, new FileItemViewModel
        {
            ReviewState = MatchReviewState.Conflict
        });

        row.Descendants()
            .Where(element => FocusReturnPolicy.IsReviewFallback(
                conflict, (string?)element.Attribute("AutomationProperties.AutomationId")))
            .Select(element => (string?)element.Attribute("AutomationProperties.AutomationId"))
            .Should().Equal("EditConflictFileNameButton", "ResolveConflictButton");
    }

    [Fact]
    public void HomePage_CtrlMReplay_RequiresChangedSelectionAndTargetsTheCurrentPairedControls()
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        string IdForName(string property) => (string)xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.Name") == $"{{x:Bind {property}, Mode=OneWay}}")
            .Attribute("AutomationProperties.AutomationId")!;
        var inclusion = IdForName("InclusionAutomationName");
        var choose = IdForName("ChooseMatchAutomationName");
        Read("scripts/validation/Test-MatchShortcutFocus.ps1").Should()
            .Contain($"$originId = '{inclusion}'")
            .And.Match("*Assert-Focus $originId $origin*Wait-PreviewSelection $selected*'space'*" +
                "Wait-PreviewSelection (2 - $selected)*Assert-Focus $originId $origin*'ctrl+m'*" +
                "Wait-PreviewSelection $selected*$targetId = $originId*$targetName = $origin*")
            .And.Match("*foreach ($file in $FirstFileName,$SecondFileName)*Matches for: $file*'esc'*" +
                $"$targetId = '{choose}'*$targetName = \"Choose match for $FirstFileName\"*" +
                "'HasKeyboardFocus'*Assert-Focus $targetId $targetName*");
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
    [InlineData("HomePage", "RevertBatchButton", "OpenCompletedFolderButton", "StackPanel")]
    [InlineData("HistoryPage", "RevertSessionButton", "ExportHistoryButton", "CommandBar")]
    [InlineData("HistoryPage", "RevertCheckedFilesButton", "ExportHistoryButton", "CommandBar")]
    public void CommandDisplacement_NativeUiaTargetsShareTheCapturedActionGroup(
        string page, string invokerId, string displacedId, string group)
    {
        var xaml = XDocument.Parse(Read($"src/MediaMatch.App/Pages/{page}.xaml"));
        XElement ById(string id) => xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == id);

        XElement ActionGroup(string id)
        {
            var parent = ById(id).Parent!;
            return parent.Name.LocalName == "AppBarElementContainer" ? parent.Parent! : parent;
        }

        var container = ActionGroup(invokerId);
        container.Name.LocalName.Should().Be(group);
        ActionGroup(displacedId).Should().BeSameAs(container);
    }

    [Theory]
    [InlineData("ChooseMatchButton", "ChooseMatch_Click", "ChooseMatchCommand")]
    [InlineData("MatchByProviderIdButton", "MatchByProviderId_Click", "MatchByProviderIdCommand")]
    [InlineData("SuggestMatchButton", "SuggestMatch_Click", "SuggestMatchCommand")]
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
    public void HomePage_RevertBatchAndCtrlZ_ObserveOneCommandCompletionAndReleaseItOnUnload()
    {
        var xaml = XDocument.Parse(Read("src/MediaMatch.App/Pages/HomePage.xaml"));
        var undo = xaml.Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == "RevertBatchButton");
        ((string?)undo.Attribute("Click")).Should().Be("RevertBatchButton_Click");
        ((string?)undo.Attribute("Command")).Should().Be("{x:Bind ViewModel.UndoLastCommand}");
        AssertShortcut(xaml, "Z");

        var code = Read("src/MediaMatch.App/Pages/HomePage.xaml.cs");
        code.Should()
            .Match("*RevertBatchButton_Click(*_focusReturn.Capture(RevertBatchButton);*")
            .And.Match("*case VirtualKey.Z *_focusReturn.Capture(RevertBatchButton, isShortcut: true);*ViewModel.UndoLastCommand.Execute(null);*")
            .And.Match("*HomePage_Loaded(*UndoLastCommand.PropertyChanged += UndoLastCommand_PropertyChanged;*HomePage_Unloaded(*UndoLastCommand.PropertyChanged -= UndoLastCommand_PropertyChanged;*")
            .And.Match("*UndoLastCommand_PropertyChanged(*nameof(ViewModel.UndoLastCommand.IsRunning)*ViewModel.UndoLastCommand.IsRunning ||*return;*_pendingUndoFocus = null;*RestoreReviewFocus(request);*");
    }

    [Fact]
    public void HistoryPage_RevertCompletionTargetsSemanticResultInfoBar()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var resultInfoBar = xaml.Descendants().Single(element =>
            (string?)element.Attribute(XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name") ==
            "HistoryRevertResultInfoBar");
        var code = Read("src/MediaMatch.App/Pages/HistoryPage.xaml.cs");
        var viewModelCode = Read(
            "src/MediaMatch.App/ViewModels/HistoryViewModel.cs");

        foreach (var scope in new[] { "RevertSession", "RevertCheckedFiles" })
        {
            var revert = xaml.Descendants().Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") == scope + "Button");
            ((string?)revert.Attribute("Click")).Should().Be(scope + "_Click");
        }
        ((string?)resultInfoBar.Attribute("Severity")).Should()
            .Be("{x:Bind ViewModel.RevertResultSeverity, Mode=OneWay}");
        ((string?)resultInfoBar.Attribute("IsOpen")).Should()
            .Be("{x:Bind ViewModel.IsRevertResultOpen, Mode=TwoWay}");
        code.Should().Contain(
                "ViewModel.RevertCompleted += ViewModel_RevertCompleted")
            .And.Contain("ViewModel.RevertCompleted -= ViewModel_RevertCompleted")
            .And.Match("*CaptureFocus();*await ViewModel.LoadHistoryCommand.ExecuteAsync(null);*QueueFocusReturn(request);*")
            .And.Contain("RunRevertAsync(RevertSessionButton, ViewModel.RevertSelectedCommand)")
            .And.Contain("RunRevertAsync(RevertCheckedFilesButton, ViewModel.RevertCheckedFilesCommand)")
            .And.Match("*CaptureFocus(invoker);*await command.ExecuteAsync(null);*finally*QueueFocusReturn(request);*")
            .And.Contain("request.ShowResult = ViewModel.LastRevertSucceeded")
            .And.Contain("request.ShowResult ? DispatcherQueuePriority.Low : DispatcherQueuePriority.High")
            .And.Match("*UpdateLayout();*request.ShowResult && ViewModel.IsRevertResultOpen && ViewModel.LastRevertSucceeded*" +
                "ShouldRestore(request, focusedElement, showResult)*FindDescendant<Button>(HistoryRevertResultInfoBar,*")
            .And.Contain("AutomationProperties.SetAutomationId(resultDismiss, \"HistoryRevertResultDismiss\")")
            .And.Contain("resultDismiss.UseSystemFocusVisuals = true")
            .And.Contain("FocusState.Keyboard or FocusState.Pointer")
            .And.Match("*HistorySessionList.Items.Count*FocusReturnPolicy.OrderHistoryTargets(*showResult,*" +
                "Candidate(resultDismiss)*Candidate(request.Invoker)*Candidate(sessionHeader,*" +
                "Candidate(sessionIndex is null ? null : HistorySessionList)*Candidate(RevertSessionButton)*" +
                "ViewModel.IsEmpty ? EmptyHistoryRenameLink : HistorySearchBox*target.Focus(request.State)*target.StartBringIntoView();*")
            .And.NotContain("ViewModel.SearchText =")
            .And.NotContain("nameof(HistoryViewModel.LastUndoSummary)");
        viewModelCode.Should().Match("*await _undoService.UndoSessionAsync(*await GuiRenameAudit.AppendUndoAsync(*" +
            "await LoadHistoryCoreAsync();*PublishRevertResult(result, entryIds, refreshed, auditFailed);*" +
            "RevertCompleted?.Invoke(this, EventArgs.Empty);*");
    }

    [Fact]
    public void HistoryPage_IntentionalMovesAcrossTheFooterOrAwayFromThePage_CancelPendingFocus()
    {
        var code = Read("src/MediaMatch.App/Pages/HistoryPage.xaml.cs");
        code.Should().Contain("Root.PreviewKeyDown += OnPreviewKeyDown")
            .And.Contain("Root.PreviewKeyDown -= OnPreviewKeyDown")
            .And.Contain("Root.AddHandler(UIElement.PointerPressedEvent, _pointerPressed, handledEventsToo: true)")
            .And.Contain("Root.RemoveHandler(UIElement.PointerPressedEvent, _pointerPressed)")
            .And.Contain("Root.GettingFocus += OnGettingFocus")
            .And.Contain("Root.GettingFocus -= OnGettingFocus")
            .And.Match("*OnGettingFocus(*CanFocusIn(args.OldFocusedElement, request.Root)*" +
                "CanFocusIn(args.NewFocusedElement, request.Root)*!App.MainWindow.HasOpenModalDialog()*CancelFocusReturn();*")
            .And.Match("*WindowActivationState.Deactivated*CancelFocusReturn();*")
            .And.Match("*Unloaded +=*CancelFocusReturn();*")
            .And.Match("*RestoreHistoryFocus(FocusRequest request,*!ReferenceEquals(request, _pendingFocus)*" +
                "!IsLoaded*ReferenceEquals(Frame?.Content, this)*ReferenceEquals(root.Content, request.Root)*" +
                "App.MainWindow.HasOpenModalDialog()*")
            .And.Contain("CanFocusIn(control, this)")
            .And.Contain("AncestorsAndSelf(focusedElement).Contains(HistoryCommandBar)")
            .And.Contain("FocusReturnPolicy.IsTitleBarNavigationPart(")
            .And.Contain("FocusManager.GetFocusedElement(root) as DependencyObject")
            .And.Match("*FocusReturnPolicy.ResolveFocusIdentity(*AutomationProperties.GetAutomationId(focusedElement), GetElementName(focusedElement)*")
            .And.Contain("FrameworkElement frameworkElement => frameworkElement.Name")
            .And.Contain("FocusReturnPolicy.IsUsableFocusedElement(");
    }

    [Fact]
    public void HomePage_OnlyRestoresThroughCurrentLoadedPage()
    {
        Read("src/MediaMatch.App/Pages/HomePage.xaml.cs").Should().Contain("_focusReturn.Capture(")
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
