using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Application.Expressions;
using MediaMatch.Core.Expressions;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class ListPanelViewModelTests
{
    [Fact]
    public async Task LoadedFiles_EditsUpdatePreviewAndInvalidateStaleExportsWithoutWritingSources()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(directory.FullName, "first.mkv");
            var second = Path.Combine(directory.FullName, "second.mp4");
            File.WriteAllText(first, "first");
            File.WriteAllText(second, "second");
            var vm = CreateViewModel(new ScribanExpressionEngine());
            vm.AddFiles([first, second]);
            await vm.ApplyPatternCommand.ExecutionTask!;
            vm.Files.Select(file => file.Output).Should().Equal("Sequence - 01", "Sequence - 02");
            vm.Pattern = "{i} - {fn}{ext}";
            vm.CanExport.Should().BeFalse();
            vm.Files.Should().OnlyContain(file => file.Output == "");
            vm.StartNumber = 3;
            vm.StepNumber = 4;
            await vm.ApplyPatternCommand.ExecutionTask!;
            vm.Files.Select(file => file.Output).Should().Equal("3 - first.mkv", "7 - second.mp4");
            vm.CanExport.Should().BeTrue();
            vm.Pattern = "{bad";
            vm.CanExport.Should().BeFalse();
            vm.Files.Should().OnlyContain(file => file.Output == "");
            vm.PatternValidationMessage.Should().Contain("Unbalanced");
            vm.Pattern = "{folder} - {file}";
            await vm.ApplyPatternCommand.ExecutionTask!;
            vm.Files[0].Output.Should().Be($"{directory.Name} - first.mkv");
            vm.StartNumber = int.MaxValue;
            await vm.ApplyPatternCommand.ExecutionTask!;
            vm.CanExport.Should().BeFalse();
            vm.PatternValidationMessage.Should().Contain("too large");
            vm.StartNumber = 1;
            await vm.ApplyPatternCommand.ExecutionTask!;
            vm.CanExport.Should().BeTrue();
            File.ReadAllText(first).Should().Be("first");
            File.ReadAllText(second).Should().Be("second");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadedFiles_SupersededRender_CannotPublishStaleOutputOrErrors(bool failLate)
    {
        using var engine = new BlockingEngine(failLate);
        var vm = new ListPanelViewModel(engine, null) { Pattern = "old" };
        var path = Path.GetTempFileName();
        try
        {
            vm.AddFiles([path]);
            var oldPreview = vm.ApplyPatternCommand.ExecutionTask!;
            await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            vm.ShellIsBusy.Should().BeTrue();
            vm.CanExport.Should().BeFalse();

            vm.Pattern = "new";
            await vm.ApplyPatternCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(10));
            vm.FormatList().Should().Be("new");
            engine.Release.Set();
            await oldPreview;
            vm.FormatList().Should().Be("new");
            vm.PatternValidationMessage.Should().BeEmpty();
            vm.CanExport.Should().BeTrue();
            vm.ShellIsBusy.Should().BeFalse();

            vm.Pattern = "pending";
            var pending = vm.ApplyPatternCommand.ExecutionTask!;
            vm.ClearCommand.Execute(null);
            await pending;
            vm.Files.Should().BeEmpty();
            vm.CanExport.Should().BeFalse();
            vm.ShellIsBusy.Should().BeFalse();
        }
        finally
        {
            engine.Release.Set();
            File.Delete(path);
        }
    }

    [Fact]
    public void ApplyPattern_GeneratedSequence_UsesStartStepAndInclusiveEnd()
    {
        var vm = CreateViewModel(new ScribanExpressionEngine());
        vm.StartNumber = 2;
        vm.StepNumber = 2;
        vm.ToNumber = 6;

        vm.ApplyPatternCommand.Execute(null);

        vm.IsGeneratedList.Should().BeTrue();
        vm.ShowToNumber.Should().BeTrue();
        vm.Files.Select(file => file.Output)
            .Should().Equal(
                "Sequence - 02",
                "Sequence - 04",
                "Sequence - 06");
        vm.Files.Should().OnlyContain(file => file.IsGenerated);
        vm.Files[0].ToString().Should().Be("Item 2 → Sequence - 02");
        vm.SendToRenameCommand.CanExecute(null).Should().BeFalse();
        vm.CanExport.Should().BeTrue();
    }

    [Fact]
    public void ApplyPattern_InvalidPattern_BlocksGenerationWithoutMutation()
    {
        var vm = CreateViewModel(new ScribanExpressionEngine());
        vm.Pattern = "{missing_token";
        vm.StatusMessage = "Before";

        vm.IsPatternValid.Should().BeFalse();
        vm.CanGenerate.Should().BeFalse();
        vm.ApplyPatternCommand.CanExecute(null).Should().BeFalse();
        vm.Files.Should().BeEmpty();
        vm.StatusMessage.Should().Be("Before");
        vm.PatternValidationMessage.Should().Contain("Unbalanced");
    }

    [Theory]
    [InlineData(1, 0, 5, "Step must be greater than zero.")]
    [InlineData(6, 1, 5, "To must be greater than or equal to Start.")]
    [InlineData(1, 1, 10002, "at most 10,000")]
    public void GeneratedSequence_InvalidBoundaries_BlockGeneration(
        int start,
        int step,
        int to,
        string expectedMessage)
    {
        var vm = CreateViewModel(new ScribanExpressionEngine());
        vm.StartNumber = start;
        vm.StepNumber = step;
        vm.ToNumber = to;

        vm.CanGenerate.Should().BeFalse();
        vm.PatternValidationMessage.Should().Contain(expectedMessage);
        vm.ApplyPatternCommand.Execute(null);
        vm.Files.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyPattern_RealFiles_UsesFileBindingsAndHidesTo()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_list_").FullName;
        try
        {
            var paths = new[]
            {
                Path.Combine(root, "first.mkv"),
                Path.Combine(root, "second.mp4")
            };
            File.WriteAllText(paths[0], "first");
            File.WriteAllText(paths[1], "second");
            var vm = CreateViewModel(new ScribanExpressionEngine());
            vm.Pattern = "{mm.pad i 2} - {fn}{ext}";
            vm.StartNumber = 3;
            vm.StepNumber = 2;
            vm.ToNumber = 3;
            vm.AddFiles(paths);

            await vm.ApplyPatternCommand.ExecuteAsync(null);

            vm.HasRealFiles.Should().BeTrue();
            vm.ShowToNumber.Should().BeFalse();
            vm.Files.Select(file => file.Output)
                .Should().Equal(
                    "03 - first.mkv",
                    "05 - second.mp4");
            vm.ShellStatusMetrics.Should().Contain("Start 3").And.Contain("Step 2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddFiles_AfterGeneratedList_ReplacesGeneratedEntriesAndSuppressesDuplicates()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_list_").FullName;
        try
        {
            var path = Path.Combine(root, "episode.mkv");
            File.WriteAllText(path, "content");
            var vm = CreateViewModel(new ScribanExpressionEngine());
            vm.ToNumber = 1;
            vm.ApplyPatternCommand.Execute(null);
            vm.Files.Should().ContainSingle(file => file.IsGenerated);

            vm.AddFiles([path, path]);
            await vm.ApplyPatternCommand.ExecutionTask!;

            vm.Files.Should().ContainSingle();
            vm.Files[0].FilePath.Should().Be(Path.GetFullPath(path));
            vm.Files[0].IsGenerated.Should().BeFalse();
            vm.Files[0].ToString().Should().StartWith(vm.Files[0].FileName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SendToRename_RealFiles_RaisesHandoffWithoutMutatingList()
    {
        var root = Directory.CreateTempSubdirectory("mediamatch_list_").FullName;
        try
        {
            var path = Path.Combine(root, "episode.mkv");
            File.WriteAllText(path, "content");
            var vm = CreateViewModel(new ScribanExpressionEngine());
            vm.AddFiles([path]);
            await vm.ApplyPatternCommand.ExecutionTask!;
            var originalOutput = vm.Files[0].Output;
            IReadOnlyList<string>? handedOff = null;
            vm.RenameHandoffRequested += (_, args) => handedOff = args.FilePaths;

            vm.SendToRenameCommand.Execute(null);

            handedOff.Should().Equal(Path.GetFullPath(path));
            vm.Files.Should().ContainSingle();
            vm.Files[0].Output.Should().Be(originalOutput);
            vm.Files[0].FilePath.Should().Be(Path.GetFullPath(path));
            vm.StatusMessage.Should().Be("Sent 1 file(s) to Rename.");

            File.Delete(path);
            handedOff = null;
            vm.SendToRenameCommand.CanExecute(null).Should().BeFalse();
            vm.SendToRenameCommand.Execute(null);
            handedOff.Should().BeNull();
            vm.StatusMessage.Should().Contain("no longer available");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FormatList_UsesCurrentOutputAndPreservesLineOrder()
    {
        var vm = CreateViewModel(new ScribanExpressionEngine());
        vm.StartNumber = 1;
        vm.StepNumber = 1;
        vm.ToNumber = 2;
        vm.ApplyPatternCommand.Execute(null);

        vm.FormatList().Should().Be(
            $"Sequence - 01{Environment.NewLine}Sequence - 02");
    }

    private static ListPanelViewModel CreateViewModel(ScribanExpressionEngine engine) =>
        new(engine, NullLogger<ListPanelViewModel>.Instance);

    private sealed class BlockingEngine(bool failLate) : IExpressionEngine, IDisposable
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();

        public bool Validate(string expression, out string? error)
        {
            error = null;
            return true;
        }

        public string Evaluate(string expression, IMediaBindings bindings)
        {
            if (expression == "old")
            {
                Started.SetResult();
                if (!Release.Wait(TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("The new preview did not complete.");
                if (failLate)
                    throw new InvalidOperationException("Stale render failed.");
            }
            return expression;
        }

        public void Dispose() => Release.Dispose();
    }
}
