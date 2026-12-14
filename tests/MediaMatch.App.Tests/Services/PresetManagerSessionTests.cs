using FluentAssertions;
using MediaMatch.App.Services;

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
            preset => preset.Name).WaitAsync(TimeSpan.FromSeconds(1));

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
            preset => preset.Name).WaitAsync(TimeSpan.FromSeconds(1));

        await action.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("editor failed");
    }

    private static PresetManagerPendingAction? TakePending(
        ref PresetManagerPendingAction? pending)
    {
        var result = pending;
        pending = null;
        return result;
    }
}
