using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace MediaMatch.Application.Tests.Services;

public sealed class ReviewedPlanServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "MediaMatch",
        nameof(ReviewedPlanServiceTests),
        Guid.NewGuid().ToString("N"));
    private readonly ReviewedPlanService _sut = new(new ChecksumService());

    [Fact]
    public async Task SaveAndLoadAsync_ValidPlan_PreservesExactReviewedPlan()
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();

        await _sut.SaveAsync(plan, planPath);
        var loaded = await _sut.LoadAsync(planPath);

        loaded.Should().BeEquivalentTo(plan);
    }

    [Fact]
    public async Task LoadAsync_SourceChangedAfterSave_RefusesPlan()
    {
        var plan = CreatePlan(sourceContents: "old");
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        await File.WriteAllTextAsync(plan.Items[0].OriginalPath, "new");

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*source changed*");
    }

    [Fact]
    public async Task LoadAsync_SourceMissingAfterSave_RefusesPlan()
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        File.Delete(plan.Items[0].OriginalPath);

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*source is missing*");
    }

    [Fact]
    public async Task LoadAsync_DestinationBecameOccupied_RefusesPlan()
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        Directory.CreateDirectory(Path.GetDirectoryName(plan.Items[0].NewPath!)!);
        await File.WriteAllTextAsync(plan.Items[0].NewPath!, "occupied");

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*destination is now occupied*");
    }

    [Fact]
    public async Task SaveAsync_ExistingPlanPath_LeavesExistingFileUntouched()
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        Directory.CreateDirectory(Path.GetDirectoryName(planPath)!);
        await File.WriteAllTextAsync(planPath, "owner content");

        var act = () => _sut.SaveAsync(plan, planPath);

        await act.Should().ThrowAsync<IOException>()
            .WithMessage("*Reviewed plan already exists*");
        (await File.ReadAllTextAsync(planPath)).Should().Be("owner content");
    }

    [Fact]
    public async Task LoadAsync_UnsupportedSchema_RefusesPlan()
    {
        var planPath = GetPlanPath();
        await _sut.SaveAsync(CreatePlan(), planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["schemaVersion"] = 2;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*schema version 2*");
    }

    [Fact]
    public async Task LoadAsync_EscapingDestination_RefusesPlan()
    {
        var planPath = GetPlanPath();
        var plan = CreatePlan();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["items"]![0]!["result"]!["newPath"] =
            Path.GetFullPath(Path.Combine(_directory, "outside.mkv"));
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>();
    }

    [Fact]
    public async Task LoadAsync_UnknownProperty_RefusesPlan()
    {
        var planPath = GetPlanPath();
        await _sut.SaveAsync(CreatePlan(), planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["unexpectedInstruction"] = "delete recursively";
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*invalid*");
    }

    [Fact]
    public async Task LoadAsync_OutputRootBecomesReparsePoint_RefusesPlan()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        Directory.Delete(plan.OutputRoot, recursive: true);
        var actualTarget = Path.Combine(_directory, "actual-output");
        Directory.CreateDirectory(actualTarget);
        try
        {
            Directory.CreateSymbolicLink(plan.OutputRoot, actualTarget);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*reparse point*");
    }

    [Fact]
    public void AddMediaMatchApplication_RegistersPortablePlanServicesAsSingletons()
    {
        var services = new ServiceCollection();
        services.AddMediaMatchApplication();

        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(ReviewedPlanService) &&
            descriptor.ImplementationType == typeof(ReviewedPlanService) &&
            descriptor.Lifetime == ServiceLifetime.Singleton);
        services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(ReviewedPlanExecutionGuard) &&
            descriptor.ImplementationType == typeof(ReviewedPlanExecutionGuard) &&
            descriptor.Lifetime == ServiceLifetime.Singleton);
    }

    [Fact]
    public async Task ApplyAsync_ValidPlan_UsesExistingApplyWithoutRematching()
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var organization = new Mock<IFileOrganizationService>(MockBehavior.Strict);
        organization
            .Setup(service => service.ApplyAsync(
                It.IsAny<FileOrganizationPlan>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(plan.Items);

        var results = await _sut.ApplyAsync(planPath, organization.Object);

        results.Should().BeEquivalentTo(plan.Items);
        organization.Verify(
            service => service.ApplyAsync(
                It.Is<FileOrganizationPlan>(candidate =>
                    candidate.Id == plan.Id &&
                    candidate.Action == plan.Action &&
                    candidate.OutputRoot == plan.OutputRoot &&
                    candidate.Items.Count == plan.Items.Count &&
                    candidate.Items[0].OriginalPath == plan.Items[0].OriginalPath &&
                    candidate.Items[0].NewPath == plan.Items[0].NewPath),
                It.IsAny<CancellationToken>()),
            Times.Once);
        organization.Verify(
            service => service.OrganizeAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ApplyAsync_ChangedSource_DoesNotInvokeExecutor()
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        await File.WriteAllTextAsync(plan.Items[0].OriginalPath, "changed");
        var organization = new Mock<IFileOrganizationService>(MockBehavior.Strict);

        var act = () => _sut.ApplyAsync(planPath, organization.Object);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>();
        organization.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ApplyAsync_SourceChangesAfterLoad_ExistingApplyGuardRefusesMutation()
    {
        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var reviewedPlanService = new ReviewedPlanService(checksum, guard);
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await reviewedPlanService.SaveAsync(plan, planPath);
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var organization = new FileOrganizationService(
            preview.Object,
            new PhysicalFileSystem(),
            reviewedPlanGuard: guard);
        var mutatingExecutor = new MutatingOrganizationService(
            organization,
            plan.Items[0].OriginalPath);

        var act = () => reviewedPlanService.ApplyAsync(planPath, mutatingExecutor);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*source changed*");
        File.Exists(plan.Items[0].NewPath!).Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private FileOrganizationPlan CreatePlan(string sourceContents = "source")
    {
        Directory.CreateDirectory(Path.Combine(_directory, "input"));
        Directory.CreateDirectory(Path.Combine(_directory, "output"));
        var source = Path.Combine(_directory, "input", "movie.mkv");
        File.WriteAllText(source, sourceContents);
        var destination = Path.Combine(_directory, "output", "Movie (2026).mkv");
        var identity = new MatchIdentity(
            MediaType.Movie,
            "Movie",
            2026,
            null,
            null,
            null,
            "TMDb",
            "42");
        return new FileOrganizationPlan(
            Guid.NewGuid(),
            Path.Combine(_directory, "output"),
            RenameAction.Move,
            [
                new FileOrganizationResult(
                    source,
                    destination,
                    1f,
                    MediaType.Movie,
                    [],
                    Success: true,
                    identity)
            ]);
    }

    private string GetPlanPath() =>
        Path.Combine(_directory, "plans", "reviewed-plan.json");

    private sealed class MutatingOrganizationService(
        IFileOrganizationService inner,
        string sourcePath) : IFileOrganizationService
    {
        public async Task<IReadOnlyList<FileOrganizationResult>> ApplyAsync(
            FileOrganizationPlan plan,
            CancellationToken ct = default)
        {
            await File.WriteAllTextAsync(sourcePath, "changed-between-validation-and-apply", ct);
            return await inner.ApplyAsync(plan, ct);
        }

        public Task<IReadOnlyList<FileOrganizationResult>> OrganizeAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<FileOrganizationResult>> OrganizeAsync(
            IReadOnlyList<string> filePaths,
            string renamePattern,
            RenameAction action,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
