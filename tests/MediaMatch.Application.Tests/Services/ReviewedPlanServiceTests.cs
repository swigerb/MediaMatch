using System.Text.Json.Nodes;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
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
    public async Task LoadAsync_LegacyIdentityWithoutExternalIds_LoadsSuccessfully()
    {
        var original = CreatePlan();
        var plan = original with
        {
            Items =
            [
                original.Items[0] with
                {
                    Identity = original.Items[0].Identity! with
                    {
                        ExternalIds = ExternalIds.Create(
                            ExternalIdType.Imdb,
                            "tt1234567")
                    }
                }
            ]
        };
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["schemaVersion"] = 1;
        document.Remove("operationsSha256");
        document["items"]![0]!["result"]!["identity"]!
            .AsObject()
            .Remove("externalIds");
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        var loaded = await _sut.LoadAsync(planPath);

        loaded.Items.Should().ContainSingle();
        loaded.Items[0].Identity!.ExternalIds.Should().BeNull();
    }

    [Fact]
    public async Task SaveAndLoadAsync_ExternalIds_PreservesNormalizedIdentity()
    {
        var original = CreatePlan();
        var externalIds = new ExternalIds(
            ImdbId: "1234567",
            TmdbId: "00042",
            WikidataId: "q84");
        var plan = original with
        {
            Items =
            [
                original.Items[0] with
                {
                    Identity = original.Items[0].Identity! with
                    {
                        ExternalIds = externalIds
                    }
                }
            ]
        };
        var planPath = GetPlanPath();

        await _sut.SaveAsync(plan, planPath);
        var loaded = await _sut.LoadAsync(planPath);

        loaded.Items[0].Identity!.ExternalIds.Should().Be(new ExternalIds(
            "tt1234567",
            "42",
            WikidataId: "Q84"));
    }

    [Fact]
    public async Task SaveAndLoadAsync_SingleExactCandidate_ProjectsEvidenceAndPreservesUnit()
    {
        var original = CreatePlan();
        var unitId = Guid.NewGuid();
        var selected = original.Items[0].Identity!;
        var plan = original with
        {
            Items =
            [
                original.Items[0] with
                {
                    Candidates = [selected],
                    UnitId = unitId
                }
            ]
        };
        var planPath = GetPlanPath();

        await _sut.SaveAsync(plan, planPath);
        var loaded = await _sut.LoadAsync(planPath);

        loaded.Items.Should().ContainSingle();
        loaded.Items[0].Identity.Should().Be(selected);
        loaded.Items[0].Candidates.Should().BeNull();
        loaded.Items[0].UnitId.Should().Be(unitId);
        ((ICollection<FileOrganizationResult>)loaded.Items).IsReadOnly.Should().BeTrue();
        ((ICollection<string>)loaded.Items[0].Warnings).IsReadOnly.Should().BeTrue();
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["items"]![0]!["result"]!.AsObject()
            .ContainsKey("candidates").Should().BeFalse();
    }

    [Fact]
    public async Task SaveAndLoadAsync_CompanionUnit_PreservesSelectionMembership()
    {
        var original = CreatePlan(itemCount: 2);
        var unitId = Guid.NewGuid();
        var plan = original with
        {
            Items = original.Items
                .Select(item => item with { UnitId = unitId })
                .ToArray()
        };
        var planPath = GetPlanPath();

        await _sut.SaveAsync(plan, planPath);
        var loaded = await _sut.LoadAsync(planPath);
        var selected = loaded.Items
            .Where(item => item.OriginalPath == loaded.Items[0].OriginalPath)
            .Select(item => item.OriginalPath)
            .ToHashSet(StringComparer.Ordinal);

        var selectedUnit = CompanionPlanBuilder.SelectUnits(loaded.Items, selected);

        selectedUnit.Should().HaveCount(2);
        selectedUnit.Should().OnlyContain(item => item.UnitId == unitId);
    }

    [Fact]
    public async Task SaveAsync_ApplyReadyItemWithMultipleCandidates_RefusesWithoutEnvelope()
    {
        var original = CreatePlan();
        var identity = original.Items[0].Identity!;
        var other = identity with
        {
            Title = "Other candidate",
            ProviderId = "other"
        };
        var plan = original with
        {
            Items =
            [
                original.Items[0] with
                {
                    Candidates = [identity, other]
                }
            ]
        };
        var planPath = GetPlanPath();

        var act = () => _sut.SaveAsync(plan, planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*ambiguous candidate evidence*");
        File.Exists(planPath).Should().BeFalse();
        (await File.ReadAllTextAsync(plan.Items[0].OriginalPath)).Should().Be("source");
        File.Exists(plan.Items[0].NewPath!).Should().BeFalse();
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
    public async Task LoadAsync_ItemRootChangedAfterSave_RefusesPlan()
    {
        var plan = CreatePlan();
        plan = plan with
        {
            OutputRoot = Path.Combine(_directory, "other"),
            Items = [plan.Items[0] with { OutputRoot = plan.OutputRoot }]
        };
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        (await _sut.LoadAsync(planPath)).Should().BeEquivalentTo(plan);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["items"]![0]!["result"]!["outputRoot"] = _directory;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*changed after the plan was saved*");
    }

    [Fact]
    public async Task LoadAsync_UnsupportedSchema_RefusesPlan()
    {
        var planPath = GetPlanPath();
        await _sut.SaveAsync(CreatePlan(), planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["schemaVersion"] = 4;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        var act = () => _sut.LoadAsync(planPath);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>()
            .WithMessage("*schema version 4*");
    }

    [Theory]
    [InlineData("action", "Copy")]
    [InlineData("schemaVersion", "1")]
    public async Task ApplyAsync_ReviewedActionOrVersionChanged_RefusesBeforeMutation(string property, string value)
    {
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document[property] = property == "schemaVersion" ? JsonValue.Create(int.Parse(value)) : JsonValue.Create(value);
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        await AssertRefusedWithoutMutationAsync(plan, planPath);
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

    [Theory]
    [MemberData(nameof(RequiredPropertyViolations))]
    public async Task ApplyAsync_RequiredPropertyViolation_RefusesWithoutMutation(
        string scope,
        string property,
        string violation)
    {
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        var target = GetObject(document, scope);
        if (violation == "missing")
            target.Remove(property);
        else
            target[property] = null;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        await AssertRefusedWithoutMutationAsync(plan, planPath);
    }

    [Theory]
    [MemberData(nameof(SchemaProperties))]
    public async Task ApplyAsync_CaseVariantProperty_RefusesWithoutMutation(
        string scope,
        string property)
    {
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        var target = GetObject(document, scope);
        var value = target[property]!.DeepClone();
        target.Remove(property);
        target[property.ToUpperInvariant()] = value;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        await AssertRefusedWithoutMutationAsync(plan, planPath);
    }

    [Theory]
    [MemberData(nameof(DuplicateProperties))]
    public async Task ApplyAsync_DuplicateProperty_RefusesWithoutMutation(
        string scope,
        string property)
    {
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        var target = GetObject(document, scope);
        var originalObject = target.ToJsonString();
        var value = target[property]!.ToJsonString();
        var duplicatedObject = originalObject.Insert(
            1,
            $"\"{property}\":{value},");
        var json = document.ToJsonString();
        await File.WriteAllTextAsync(
            planPath,
            json.Replace(originalObject, duplicatedObject, StringComparison.Ordinal));

        await AssertRefusedWithoutMutationAsync(plan, planPath);
    }

    [Fact]
    public async Task ApplyAsync_DuplicateCaseVariantAction_RefusesWithoutMutation()
    {
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var json = await File.ReadAllTextAsync(planPath);
        json = json.Replace(
            "\"action\": \"Copy\"",
            "\"action\": \"Copy\", \"ACTION\": \"Move\"",
            StringComparison.Ordinal);
        await File.WriteAllTextAsync(planPath, json);

        await AssertRefusedWithoutMutationAsync(plan, planPath);
    }

    [Fact]
    public async Task ApplyAsync_NullItem_RefusesWithoutMutation()
    {
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        await _sut.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["items"] = new JsonArray((JsonNode?)null);
        await File.WriteAllTextAsync(planPath, document.ToJsonString());

        await AssertRefusedWithoutMutationAsync(plan, planPath);
    }

    [Fact]
    public async Task ApplyAsync_NullWarnings_AcceptsAndAppliesPlan()
    {
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var service = new ReviewedPlanService(checksum, guard);
        await service.SaveAsync(plan, planPath);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["items"]![0]!["result"]!["warnings"] = null;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());
        var organization = new FileOrganizationService(
            new Mock<IRenamePreviewService>(MockBehavior.Strict).Object,
            new PhysicalFileSystem(),
            reviewedPlanGuard: guard);

        var results = await service.ApplyAsync(planPath, organization);

        results.Should().OnlyContain(result => result.Success && result.Warnings.Count == 0);
        (await File.ReadAllTextAsync(plan.Items[0].OriginalPath)).Should().Be("source");
        (await File.ReadAllTextAsync(plan.Items[0].NewPath!)).Should().Be("source");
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

        var results = await reviewedPlanService.ApplyAsync(planPath, mutatingExecutor);

        results.Should().OnlyContain(result =>
            !result.Success &&
            result.Warnings.Any(warning => warning.Contains("source changed")));
        File.Exists(plan.Items[0].NewPath!).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyAsync_ValidPlan_HashesAtLoadAndImmediatelyBeforeMutation()
    {
        var checksum = new CountingChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var reviewedPlanService = new ReviewedPlanService(checksum, guard);
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await reviewedPlanService.SaveAsync(plan, planPath);
        checksum.Reset();
        var organization = new FileOrganizationService(
            new Mock<IRenamePreviewService>(MockBehavior.Strict).Object,
            new PhysicalFileSystem(),
            reviewedPlanGuard: guard);

        var results = await reviewedPlanService.ApplyAsync(planPath, organization);

        results.Should().OnlyContain(result => result.Success);
        checksum.ComputeCount.Should().Be(2);
    }

    [Fact]
    public async Task ApplyAsync_SecondSourceChangesAfterFirstMutation_RollsBackFirst()
    {
        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var service = new ReviewedPlanService(checksum, guard);
        var plan = CreatePlan(itemCount: 2);
        var planPath = GetPlanPath();
        await service.SaveAsync(plan, planPath);
        var fileSystem = new TamperAfterMoveFileSystem(
            new PhysicalFileSystem(),
            plan.Items[1].OriginalPath);
        var organization = new FileOrganizationService(
            new Mock<IRenamePreviewService>(MockBehavior.Strict).Object,
            fileSystem,
            reviewedPlanGuard: guard);

        var results = await service.ApplyAsync(planPath, organization);

        (await File.ReadAllTextAsync(plan.Items[0].OriginalPath)).Should().Be("source-0");
        File.Exists(plan.Items[0].NewPath!).Should().BeFalse();
        (await File.ReadAllTextAsync(plan.Items[1].OriginalPath)).Should().Be("tampered");
        File.Exists(plan.Items[1].NewPath!).Should().BeFalse();
        results.Should().OnlyContain(result => !result.Success);
    }

    [Fact]
    public async Task ApplyAsync_DestinationCreatedAfterLoad_DoesNotOverwriteOwner()
    {
        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var service = new ReviewedPlanService(checksum, guard);
        var plan = CreatePlan();
        var planPath = GetPlanPath();
        await service.SaveAsync(plan, planPath);
        var organization = new CreateDestinationOrganizationService(
            new FileOrganizationService(
                new Mock<IRenamePreviewService>(MockBehavior.Strict).Object,
                new PhysicalFileSystem(),
                reviewedPlanGuard: guard),
            plan.Items[0].NewPath!);

        var results = await service.ApplyAsync(planPath, organization);

        (await File.ReadAllTextAsync(plan.Items[0].NewPath!)).Should().Be("owner");
        (await File.ReadAllTextAsync(plan.Items[0].OriginalPath)).Should().Be("source");
        results.Should().OnlyContain(result => !result.Success);
    }

    [Fact]
    public async Task ApplyAsync_LoadedHandleExecutesImmutablePlanAfterPlanFileSwap()
    {
        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var service = new ReviewedPlanService(checksum, guard);
        var plan = CreatePlan(action: RenameAction.Copy);
        var planPath = GetPlanPath();
        await service.SaveAsync(plan, planPath);
        var reviewedPlan = await service.LoadHandleAsync(planPath);
        var swappedDestination = Path.Combine(plan.OutputRoot, "SWAPPED-UNREVIEWED.mkv");
        var document = JsonNode.Parse(await File.ReadAllTextAsync(planPath))!.AsObject();
        document["action"] = "Move";
        document["items"]![0]!["result"]!["newPath"] = swappedDestination;
        await File.WriteAllTextAsync(planPath, document.ToJsonString());
        var organization = new FileOrganizationService(
            new Mock<IRenamePreviewService>(MockBehavior.Strict).Object,
            new PhysicalFileSystem(),
            reviewedPlanGuard: guard);

        var results = await service.ApplyAsync(reviewedPlan, organization);

        reviewedPlan.Action.Should().Be(RenameAction.Copy);
        results.Should().ContainSingle().Which.NewPath.Should().Be(plan.Items[0].NewPath);
        (await File.ReadAllTextAsync(plan.Items[0].OriginalPath)).Should().Be("source");
        File.Exists(plan.Items[0].NewPath!).Should().BeTrue();
        File.Exists(swappedDestination).Should().BeFalse();
        ((ICollection<FileOrganizationResult>)reviewedPlan.Items).IsReadOnly.Should().BeTrue();
        ((ICollection<string>)reviewedPlan.Items[0].Warnings).IsReadOnly.Should().BeTrue();
    }

    [Fact]
    public async Task ApplyAsync_HandleRejectsServiceFromAnotherComposition()
    {
        var checksum = new ChecksumService();
        var service = new ReviewedPlanService(checksum);
        var otherService = new ReviewedPlanService(checksum);
        var planPath = GetPlanPath();
        await service.SaveAsync(CreatePlan(), planPath);
        var handle = await service.LoadHandleAsync(planPath);
        var organization = new Mock<IFileOrganizationService>(MockBehavior.Strict);

        var act = () => otherService.ApplyAsync(handle, organization.Object);

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*another plan service*");
        organization.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    public static IEnumerable<object[]> RequiredPropertyViolations()
    {
        foreach (var property in SchemaProperties().Select(data =>
                     ((string)data[0], (string)data[1])))
        {
            yield return [property.Item1, property.Item2, "missing"];
            if (property.Item2 != "warnings")
                yield return [property.Item1, property.Item2, "null"];
        }
    }

    public static IEnumerable<object[]> SchemaProperties()
    {
        yield return ["$", "schemaVersion"];
        yield return ["$", "operationsSha256"];
        yield return ["$", "planId"];
        yield return ["$", "outputRoot"];
        yield return ["$", "action"];
        yield return ["$", "items"];
        yield return ["$.items[0]", "result"];
        yield return ["$.items[0]", "sourceSha256"];
        yield return ["$.items[0].result", "originalPath"];
        yield return ["$.items[0].result", "newPath"];
        yield return ["$.items[0].result", "matchConfidence"];
        yield return ["$.items[0].result", "mediaType"];
        yield return ["$.items[0].result", "warnings"];
        yield return ["$.items[0].result", "success"];
        yield return ["$.items[0].result.identity", "mediaType"];
        yield return ["$.items[0].result.identity", "title"];
        yield return ["$.items[0].result.identity", "providerSource"];
        yield return ["$.items[0].result.identity", "displayText"];
    }

    public static IEnumerable<object[]> DuplicateProperties()
    {
        yield return ["$", "action"];
        yield return ["$.items[0]", "sourceSha256"];
        yield return ["$.items[0].result", "originalPath"];
        yield return ["$.items[0].result.identity", "title"];
    }

    private FileOrganizationPlan CreatePlan(
        string sourceContents = "source",
        RenameAction action = RenameAction.Move,
        int itemCount = 1)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "input"));
        Directory.CreateDirectory(Path.Combine(_directory, "output"));
        var items = new List<FileOrganizationResult>(itemCount);
        for (var index = 0; index < itemCount; index++)
        {
            var source = Path.Combine(_directory, "input", $"movie-{index}.mkv");
            File.WriteAllText(
                source,
                itemCount == 1 ? sourceContents : $"source-{index}");
            var destination = Path.Combine(
                _directory,
                "output",
                $"Movie-{index} (2026).mkv");
            var identity = new MatchIdentity(
                MediaType.Movie,
                $"Movie-{index}",
                2026,
                null,
                null,
                null,
                "TMDb",
                index.ToString());
            items.Add(new FileOrganizationResult(
                source,
                destination,
                1f,
                MediaType.Movie,
                [],
                Success: true,
                identity));
        }

        return new FileOrganizationPlan(
            Guid.NewGuid(),
            Path.Combine(_directory, "output"),
            action,
            items);
    }

    private string GetPlanPath() =>
        Path.Combine(_directory, "plans", "reviewed-plan.json");

    private async Task AssertRefusedWithoutMutationAsync(
        FileOrganizationPlan plan,
        string planPath)
    {
        var checksum = new ChecksumService();
        var guard = new ReviewedPlanExecutionGuard(checksum);
        var service = new ReviewedPlanService(checksum, guard);
        var organization = new FileOrganizationService(
            new Mock<IRenamePreviewService>(MockBehavior.Strict).Object,
            new PhysicalFileSystem(),
            reviewedPlanGuard: guard);

        var act = () => service.ApplyAsync(planPath, organization);

        await act.Should().ThrowAsync<ReviewedPlanValidationException>();
        (await File.ReadAllTextAsync(plan.Items[0].OriginalPath))
            .Should().Be("source");
        File.Exists(plan.Items[0].NewPath!).Should().BeFalse();
    }

    private static JsonObject GetObject(JsonObject document, string scope)
    {
        if (scope == "$")
            return document;

        var item = document["items"]![0]!.AsObject();
        if (scope == "$.items[0]")
            return item;

        var result = item["result"]!.AsObject();
        return scope == "$.items[0].result"
            ? result
            : result["identity"]!.AsObject();
    }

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

    private sealed class TamperAfterMoveFileSystem(
        IFileSystem inner,
        string tamperPath) : IFileSystem
    {
        private bool _tampered;

        public bool FileExists(string path) => inner.FileExists(path);

        public FileArtifactIdentity? GetFileArtifactIdentity(string path) =>
            inner.GetFileArtifactIdentity(path);

        public void MoveFile(string source, string destination)
        {
            inner.MoveFile(source, destination);
            if (_tampered)
                return;

            _tampered = true;
            File.WriteAllText(tamperPath, "tampered");
        }

        public void CopyFile(string source, string destination) =>
            inner.CopyFile(source, destination);

        public void CreateHardLink(string link, string target) =>
            inner.CreateHardLink(link, target);

        public void CreateSymbolicLink(string link, string target) =>
            inner.CreateSymbolicLink(link, target);

        public void DeleteFile(string path) => inner.DeleteFile(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void DeleteDirectoryIfEmpty(string path) =>
            inner.DeleteDirectoryIfEmpty(path);

        public Task CloneFileAsync(
            string source,
            string destination,
            CancellationToken ct = default) =>
            inner.CloneFileAsync(source, destination, ct);
    }

    private sealed class CreateDestinationOrganizationService(
        IFileOrganizationService inner,
        string destination) : IFileOrganizationService
    {
        public Task<IReadOnlyList<FileOrganizationResult>> ApplyAsync(
            FileOrganizationPlan plan,
            CancellationToken ct = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, "owner");
            return inner.ApplyAsync(plan, ct);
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

    private sealed class CountingChecksumService : IChecksumService
    {
        private readonly ChecksumService _inner = new();

        public int ComputeCount { get; private set; }

        public void Reset() => ComputeCount = 0;

        public async Task<string> ComputeAsync(
            string filePath,
            ChecksumAlgorithm algorithm,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            ComputeCount++;
            return await _inner.ComputeAsync(filePath, algorithm, progress, ct);
        }

        public Task<bool> VerifyAsync(
            string filePath,
            string expectedHash,
            ChecksumAlgorithm algorithm,
            CancellationToken ct = default) =>
            _inner.VerifyAsync(filePath, expectedHash, algorithm, ct);
    }
}
