using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class FocusReturnUiRegressionTests
{
    [Fact]
    public void HomePage_MatchAndManualRecoveryShareInReviewFocusRestoration()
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
        matchButton.Attribute("IsEnabled").Should().BeNull(
            "the native SplitButton flyout remains usable before files are loaded");
        var compactCode = string.Concat(
            code.Where(character => !char.IsWhiteSpace(character)));
        code.Should().Contain("await ViewModel.MatchCommand.ExecuteAsync(null);")
            .And.Contain("ViewModel.MatchCommand.CanExecute(null)")
            .And.Contain(
                "FocusManager.GetFocusedElement(XamlRoot) as Control")
            .And.Contain(
                "FocusReturnPolicy.ShouldRestore(")
            .And.Contain(
                "FindActionableReviewControl(affectedRow)")
            .And.Contain("originalFocusState == FocusState.Keyboard")
            .And.Contain("target.Focus(focusState)");
        compactCode.Should()
            .Contain(
                "RestoreReviewFocus(returnTarget,\"MatchPreviewButton\",affectedRow:null")
            .And.Contain(
                "RestoreReviewFocus(button,\"ChooseMatchButton\",pair,originalFocusState,preferAffectedRow:true)")
            .And.Contain(
                "RestoreReviewFocus(button,\"MatchByProviderIdButton\",pair");
    }

    [Fact]
    public void HistoryPage_RevertCompletionTargetsSemanticResultInfoBar()
    {
        var xaml = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HistoryPage.xaml"));
        var resultInfoBar = xaml.Descendants()
            .Single(element =>
                (string?)element.Attribute(
                    XNamespace.Get(
                        "http://schemas.microsoft.com/winfx/2006/xaml") +
                    "Name") == "HistoryRevertResultInfoBar");
        var code = Read("src/MediaMatch.App/Pages/HistoryPage.xaml.cs");
        var viewModelCode = Read(
            "src/MediaMatch.App/ViewModels/HistoryViewModel.cs");

        ((string?)resultInfoBar.Attribute("Severity")).Should()
            .Be("{x:Bind ViewModel.RevertResultSeverity, Mode=OneWay}");
        ((string?)resultInfoBar.Attribute("IsOpen")).Should()
            .Be("{x:Bind ViewModel.IsRevertResultOpen, Mode=TwoWay}");
        code.Should().Contain(
                "ViewModel.RevertCompleted += ViewModel_RevertCompleted")
            .And.Contain("FocusReturnPolicy.ShouldRestore(")
            .And.Contain("ViewModel.IsRevertResultOpen")
            .And.Contain("FindDescendant<Button>")
            .And.Contain(
                "\"HistoryRevertResultDismiss\"")
            .And.Contain("restoreCapturedElement: restoreResult")
            .And.Contain("HistoryRevertResultInfoBar.UpdateLayout()")
            .And.Contain("originalFocusState == FocusState.Keyboard")
            .And.Contain("resultDismiss.Focus(focusState)")
            .And.NotContain("nameof(HistoryViewModel.LastUndoSummary)");
        viewModelCode.IndexOf(
                "await LoadHistoryCoreAsync(preserveRevertResult: true);",
                StringComparison.Ordinal)
            .Should().BeLessThan(viewModelCode.IndexOf(
                "RevertCompleted?.Invoke(this, EventArgs.Empty);",
                StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("src/MediaMatch.App/Pages/HomePage.xaml.cs")]
    [InlineData("src/MediaMatch.App/Pages/HistoryPage.xaml.cs")]
    public void Pages_ResolveFocusedTitleBarPartsByNameLikeUia(string path)
    {
        var compactCode = string.Concat(
            Read(path).Where(character => !char.IsWhiteSpace(character)));

        compactCode.Should()
            .Contain(
                "FocusManager.GetFocusedElement(XamlRoot)asDependencyObject")
            .And.Contain(
                "FocusReturnPolicy.ResolveFocusIdentity(AutomationProperties.GetAutomationId(focusedElement),GetElementName(focusedElement))")
            .And.Contain(
                "FocusReturnPolicy.IsUsableFocusedElement(")
            .And.Contain("FrameworkElementframeworkElement=>frameworkElement.Name")
            .And.NotContain(
                "focusedAutomationId:focusedElementisnull?null:AutomationProperties.GetAutomationId(focusedElement)");
    }

    [Fact]
    public void HomePage_ResolvesCandidateIdentityThroughHeadlessPolicy()
    {
        var compactCode = string.Concat(
            Read("src/MediaMatch.App/Pages/HomePage.xaml.cs")
                .Where(character => !char.IsWhiteSpace(character)));

        compactCode.Should()
            .Contain("FocusReturnPolicy.ResolveCandidateIdentity(")
            .And.NotContain(
                "AutomationProperties.GetAutomationId(control)??fallbackAutomationId");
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
