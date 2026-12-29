using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.App.Services;
using Moq;

namespace MediaMatch.App.Tests.Services;

public sealed class PresetManagerSessionTests
{
    private enum ManagerResult
    {
        None,
        Primary,
        Cancel
    }

    private sealed record TestPreset(string Name);

    [Fact]
    public async Task AddPrimaryThenCancel_CompletesAndAllowsAnotherSession()
    {
        var presets = new List<TestPreset>();
        PresetManagerPendingAction? pending = null;
        var showCount = 0;

        var result = await PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                showCount++;
                if (showCount == 1)
                {
                    pending = PresetManagerPendingAction.Add;
                    return Task.FromResult(ManagerResult.None);
                }

                return Task.FromResult(ManagerResult.Cancel);
            },
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Named"))),
            preset => preset.Name);

        result.Should().Be(ManagerResult.Cancel);
        presets.Should().Equal(new TestPreset("Named"));
        showCount.Should().Be(2);

        var secondResult = await PresetManagerSession.RunAsync(
            presets,
            () => Task.FromResult(ManagerResult.Cancel),
            () => null,
            _ => throw new InvalidOperationException("No editor should run."),
            preset => preset.Name);

        secondResult.Should().Be(ManagerResult.Cancel);
    }

    [Fact]
    public async Task AddPrimaryThenSave_ReturnsPrimaryWithPreset()
    {
        var presets = new List<TestPreset>();
        PresetManagerPendingAction? pending = null;
        var showCount = 0;

        var result = await PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                showCount++;
                if (showCount == 1)
                {
                    pending = PresetManagerPendingAction.Add;
                    return Task.FromResult(ManagerResult.None);
                }

                return Task.FromResult(ManagerResult.Primary);
            },
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Added"))),
            preset => preset.Name);

        result.Should().Be(ManagerResult.Primary);
        presets.Should().Equal(new TestPreset("Added"));
        showCount.Should().Be(2);
    }

    [Fact]
    public async Task EditorCancel_ReShowsManagerThenCompletes()
    {
        var presets = new List<TestPreset>();
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Add;
        var showCount = 0;

        var result = await PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                showCount++;
                return Task.FromResult(
                    showCount == 1 ? ManagerResult.None : ManagerResult.Cancel);
            },
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(false, null)),
            preset => preset.Name);

        result.Should().Be(ManagerResult.Cancel);
        presets.Should().BeEmpty();
        showCount.Should().Be(2);
    }

    [Fact]
    public async Task EditPrimary_ReplacesPresetAtPendingIndex()
    {
        var presets = new List<TestPreset> { new("Original"), new("Other") };
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Edit(0);
        var showCount = 0;

        var result = await PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                showCount++;
                return Task.FromResult(
                    showCount == 1 ? ManagerResult.None : ManagerResult.Primary);
            },
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Updated"))),
            preset => preset.Name);

        result.Should().Be(ManagerResult.Primary);
        presets.Should().Equal(new TestPreset("Updated"), new TestPreset("Other"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankEditorName_IsNotAdded(string name)
    {
        var presets = new List<TestPreset>();
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Add;
        var showCount = 0;

        await PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                showCount++;
                return Task.FromResult(
                    showCount == 1 ? ManagerResult.None : ManagerResult.Cancel);
            },
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset(name))),
            preset => preset.Name);

        presets.Should().BeEmpty();
        showCount.Should().Be(2);
    }

    [Fact]
    public async Task ManagerShowFault_FaultsSessionInsteadOfHanging()
    {
        var presets = new List<TestPreset>();

        var action = () => PresetManagerSession.RunAsync<ManagerResult, TestPreset>(
            presets,
            () => throw new InvalidOperationException("show failed"),
            () => null,
            _ => throw new InvalidOperationException("Editor should not run."),
            preset => preset.Name).WaitAsync(TimeSpan.FromSeconds(60));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("show failed");
    }

    [Fact]
    public async Task EditorFault_FaultsSessionInsteadOfHanging()
    {
        var presets = new List<TestPreset>();
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Add;

        var action = () => PresetManagerSession.RunAsync(
            presets,
            () => Task.FromResult(ManagerResult.None),
            () => TakePending(ref pending),
            _ => throw new InvalidOperationException("editor failed"),
            preset => preset.Name).WaitAsync(TimeSpan.FromSeconds(60));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("editor failed");
    }

    [Fact]
    public async Task AcceptedEdit_PersistsBeforeCommittingInMemory()
    {
        var presets = new List<TestPreset> { new("Original") };
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Edit(0);
        var persisted = false;
        var changed = false;
        var showCount = 0;

        await PresetManagerSession.RunAsync(
            presets,
            () => Task.FromResult(
                ++showCount == 1 ? ManagerResult.None : ManagerResult.Cancel),
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Updated"))),
            preset => preset.Name,
            async (_, cancellationToken) =>
            {
                cancellationToken.IsCancellationRequested.Should().BeFalse();
                presets.Should().Equal(new TestPreset("Original"));
                await Task.Yield();
                persisted = true;
            },
            () => changed = true);

        persisted.Should().BeTrue();
        changed.Should().BeTrue();
        presets.Should().Equal(new TestPreset("Updated"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_PersistsOnlyAfterConfirmation(bool confirmed)
    {
        var presets = new List<TestPreset> { new("Keep"), new("Delete") };
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Delete(1);
        var persistCount = 0;
        var showCount = 0;

        await PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                showCount++;
                return Task.FromResult(
                    showCount == 1 ? ManagerResult.None : ManagerResult.Cancel);
            },
            () => TakePending(ref pending),
            _ => throw new InvalidOperationException("Delete must not open an editor."),
            preset => preset.Name,
            (proposed, _) =>
            {
                persistCount++;
                proposed.Should().Equal(new TestPreset("Keep"));
                presets.Should().Equal(new TestPreset("Keep"), new TestPreset("Delete"));
                return Task.CompletedTask;
            },
            confirmDelete: preset =>
            {
                preset.Name.Should().Be("Delete");
                return Task.FromResult(confirmed);
            });

        persistCount.Should().Be(confirmed ? 1 : 0);
        presets.Should().Equal(confirmed
            ? new[] { new TestPreset("Keep") }
            : new[] { new TestPreset("Keep"), new TestPreset("Delete") });
    }

    [Fact]
    public async Task PersistFailure_LeavesPresetsUnchanged()
    {
        var presets = new List<TestPreset> { new("Original") };
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Edit(0);

        var action = () => PresetManagerSession.RunAsync(
            presets,
            () => Task.FromResult(ManagerResult.None),
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Updated"))),
            preset => preset.Name,
            (_, _) => throw new IOException("disk full"));

        await action.Should().ThrowAsync<IOException>().WithMessage("disk full");
        presets.Should().Equal(new TestPreset("Original"));
    }

    [Fact]
    public async Task CancellationDuringSuccessfulPersistence_CommitsDiskState()
    {
        var presets = new List<TestPreset> { new("Original") };
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Edit(0);
        using var cancellation = new CancellationTokenSource();

        var action = () => PresetManagerSession.RunAsync(
            presets,
            () => Task.FromResult(ManagerResult.None),
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Updated"))),
            preset => preset.Name,
            (_, _) =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            },
            cancellationToken: cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        presets.Should().Equal(new TestPreset("Updated"));
    }

    [Fact]
    public async Task CancellationBeforePersistence_DoesNotChangePreset()
    {
        var presets = new List<TestPreset> { new("Original") };
        PresetManagerPendingAction? pending = PresetManagerPendingAction.Edit(0);
        using var cancellation = new CancellationTokenSource();
        var persistCalled = false;

        var action = () => PresetManagerSession.RunAsync(
            presets,
            () =>
            {
                cancellation.Cancel();
                return Task.FromResult(ManagerResult.None);
            },
            () => TakePending(ref pending),
            _ => Task.FromResult(new PresetEditorSessionResult<TestPreset>(
                true,
                new TestPreset("Updated"))),
            preset => preset.Name,
            (_, _) =>
            {
                persistCalled = true;
                return Task.CompletedTask;
            },
            cancellationToken: cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        persistCalled.Should().BeFalse();
        presets.Should().Equal(new TestPreset("Original"));
    }

    [Fact]
    public async Task SavePresetsAsync_UpdatesOnlyPresets()
    {
        var repository = new Mock<ISettingsRepository>();
        var settings = new AppSettings
        {
            RenamePatterns = new RenameSettings
            {
                MoviePattern = "keep-movie",
                SeriesPattern = "keep-series"
            },
            Presets = [new() { Name = "Old" }]
        };
        Action<AppSettings>? update = null;
        repository
            .Setup(r => r.UpdateAsync(It.IsAny<Action<AppSettings>>(), It.IsAny<CancellationToken>()))
            .Callback<Action<AppSettings>, CancellationToken>((candidate, _) => update = candidate)
            .Returns(Task.CompletedTask);
        var presets = new List<PresetDefinitionSettings>
        {
            new() { Name = "New" }
        };

        await PresetManagerSession.SavePresetsAsync(repository.Object, presets);
        update.Should().NotBeNull();
        update!(settings);

        settings.Presets.Should().ContainSingle().Which.Name.Should().Be("New");
        settings.PresetStarterSeedVersion.Should()
            .Be(PresetStarterCatalog.CurrentSeedVersion);
        settings.RenamePatterns.MoviePattern.Should().Be("keep-movie");
        settings.RenamePatterns.SeriesPattern.Should().Be("keep-series");
    }

    private static PresetManagerPendingAction? TakePending(
        ref PresetManagerPendingAction? pending)
    {
        var result = pending;
        pending = null;
        return result;
    }
}
