using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Services;

/// <summary>
/// Persists and revalidates reviewed organization plans for later execution.
/// </summary>
public sealed class ReviewedPlanService
{
    private const int _baseSchemaVersion = 2;
    private const int _extendedSchemaVersion = 3;
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter(
                namingPolicy: null,
                allowIntegerValues: false)
        }
    };

    private readonly IChecksumService _checksumService;
    private readonly ReviewedPlanExecutionGuard _executionGuard;

    /// <summary>
    /// Initializes a portable reviewed-plan service.
    /// </summary>
    /// <param name="checksumService">Service used to bind each source file to the reviewed plan.</param>
    /// <param name="executionGuard">Guard that repeats validation inside the apply workflow.</param>
    public ReviewedPlanService(
        IChecksumService checksumService,
        ReviewedPlanExecutionGuard? executionGuard = null)
    {
        ArgumentNullException.ThrowIfNull(checksumService);
        _checksumService = checksumService;
        _executionGuard = executionGuard ?? new ReviewedPlanExecutionGuard(checksumService);
    }

    /// <summary>
    /// Saves an approved plan without overwriting an existing plan file.
    /// </summary>
    /// <param name="plan">The exact reviewed plan to persist.</param>
    /// <param name="planPath">Destination plan file path.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task SaveAsync(
        FileOrganizationPlan plan,
        string planPath,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(planPath);
        ct.ThrowIfCancellationRequested();

        var reviewedPlan = FreezePlan(plan);
        ValidatePlanShape(reviewedPlan);
        var items = new List<ReviewedPlanItem>(reviewedPlan.Items.Count);
        foreach (var item in reviewedPlan.Items)
        {
            ct.ThrowIfCancellationRequested();
            ValidatePlanItem(reviewedPlan, item);
            await ValidateOccupiedDestinationAsync(item, ct).ConfigureAwait(false);
            var sourceHash = await _checksumService
                .ComputeAsync(item.OriginalPath, ChecksumAlgorithm.Sha256, ct: ct)
                .ConfigureAwait(false);
            if (item.ConflictResolution == ConflictResolution.Replace &&
                !string.Equals(
                    sourceHash,
                    item.ReviewedSourceSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ReviewedPlanValidationException(
                    $"Reviewed replacement source changed: {item.OriginalPath}");
            }
            items.Add(new ReviewedPlanItem(
                item with { Candidates = null },
                sourceHash));
        }

        var fullPlanPath = Path.GetFullPath(planPath);
        var planDirectory = Path.GetDirectoryName(fullPlanPath);
        if (string.IsNullOrEmpty(planDirectory))
            throw new ReviewedPlanValidationException($"Plan path has no parent directory: {fullPlanPath}");

        Directory.CreateDirectory(planDirectory);
        if (File.Exists(fullPlanPath))
            throw new IOException($"Reviewed plan already exists: {fullPlanPath}");

        var document = new ReviewedPlanDocument(
            reviewedPlan.CleanupRoots is not null ||
            reviewedPlan.Items.Any(item => item.OutputRoot is not null)
                ? _extendedSchemaVersion
                : _baseSchemaVersion,
            reviewedPlan.Id,
            reviewedPlan.OutputRoot,
            reviewedPlan.Action,
            items,
            CleanupRoots: reviewedPlan.CleanupRoots);
        document = document with { OperationsSha256 = ComputeOperationsHash(document) };
        var tempPath = Path.Combine(planDirectory, $"{Guid.NewGuid():N}.reviewed-plan.tmp");
        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, document, _jsonOptions, ct)
                    .ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, fullPlanPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    /// <summary>
    /// Loads a plan and revalidates each source fingerprint and destination occupancy.
    /// </summary>
    /// <param name="planPath">Saved plan file path.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The exact validated organization plan.</returns>
    public async Task<FileOrganizationPlan> LoadAsync(
        string planPath,
        CancellationToken ct = default)
        => (await LoadWithFingerprintsAsync(planPath, ct).ConfigureAwait(false)).Plan;

    /// <summary>
    /// Loads a plan into an immutable handle that retains the validated fingerprint snapshot.
    /// </summary>
    /// <param name="planPath">Saved plan file path.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An opaque handle for display and subsequent execution of that exact plan.</returns>
    public async Task<ReviewedPlanHandle> LoadHandleAsync(
        string planPath,
        CancellationToken ct = default)
    {
        var loaded = await LoadWithFingerprintsAsync(planPath, ct).ConfigureAwait(false);
        return new ReviewedPlanHandle(this, loaded.Plan, loaded.SourceHashes);
    }

    private async Task<ValidatedReviewedPlan> LoadWithFingerprintsAsync(
        string planPath,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planPath);
        ct.ThrowIfCancellationRequested();

        JsonDocument json;
        ReviewedPlanDocument document;
        try
        {
            await using var stream = new FileStream(
                Path.GetFullPath(planPath),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            json = await JsonDocument.ParseAsync(stream, cancellationToken: ct)
                .ConfigureAwait(false);
            using (json)
            {
                ValidateSchema(json.RootElement);
                document = JsonSerializer.Deserialize<ReviewedPlanDocument>(
                    json.RootElement,
                    _jsonOptions)
                ?? throw new ReviewedPlanValidationException("The reviewed plan is empty.");
            }
        }
        catch (ReviewedPlanValidationException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new ReviewedPlanValidationException("The reviewed plan JSON is invalid.", ex);
        }
        catch (NotSupportedException ex)
        {
            throw new ReviewedPlanValidationException(
                "The reviewed plan contains unsupported values.",
                ex);
        }

        if (document.SchemaVersion is not (1 or _baseSchemaVersion or _extendedSchemaVersion))
        {
            throw new ReviewedPlanValidationException(
                $"Unsupported reviewed plan schema version {document.SchemaVersion}.");
        }
        if (document.SchemaVersion != 1 &&
            !string.Equals(document.OperationsSha256, ComputeOperationsHash(document), StringComparison.OrdinalIgnoreCase))
        {
            throw new ReviewedPlanValidationException(
                "The reviewed operations changed after the plan was saved. Generate and review a new plan.");
        }

        FileOrganizationPlan plan;
        try
        {
            plan = FreezePlan(new FileOrganizationPlan(
                document.PlanId,
                document.OutputRoot,
                document.Action,
                document.Items
                    .Select(item => item.Result with
                    {
                        Warnings = item.Result.Warnings ?? []
                    })
                    .ToList(),
                document.CleanupRoots));
            ValidatePlanShape(plan);

            foreach (var item in document.Items)
            {
                ct.ThrowIfCancellationRequested();
                ValidatePlanItem(plan, item.Result);

                if (string.IsNullOrWhiteSpace(item.SourceSha256))
                {
                    throw new ReviewedPlanValidationException(
                        $"Reviewed plan source fingerprint is missing for {item.Result.OriginalPath}.");
                }

                if (!File.Exists(item.Result.OriginalPath))
                {
                    throw new ReviewedPlanValidationException(
                        $"Reviewed source is missing: {item.Result.OriginalPath}");
                }

                var currentHash = await _checksumService
                    .ComputeAsync(item.Result.OriginalPath, ChecksumAlgorithm.Sha256, ct: ct)
                    .ConfigureAwait(false);
                if (!string.Equals(
                        currentHash,
                        item.SourceSha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new ReviewedPlanValidationException(
                        $"Reviewed source changed after plan approval: {item.Result.OriginalPath}");
                }
                if (item.Result.ConflictResolution == ConflictResolution.Replace &&
                    !string.Equals(
                        currentHash,
                        item.Result.ReviewedSourceSha256,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new ReviewedPlanValidationException(
                        $"Reviewed replacement source changed: {item.Result.OriginalPath}");
                }

                await ValidateOccupiedDestinationAsync(item.Result, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (ReviewedPlanValidationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is
            ArgumentException or
            NotSupportedException or
            PathTooLongException)
        {
            throw new ReviewedPlanValidationException(
                "The reviewed plan contains an invalid path or value.",
                ex);
        }

        var sourceHashes = document.Items.ToDictionary(
            item => item.Result.OriginalPath,
            item => item.SourceSha256,
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        return new ValidatedReviewedPlan(plan, sourceHashes);
    }

    // Bind ordered operations, not display-only metadata or the JSON file's whitespace.
    private static string ComputeOperationsHash(ReviewedPlanDocument document)
    {
        if (document.SchemaVersion == _extendedSchemaVersion)
        {
            return HashOperations(document, item => new
            {
                document.CleanupRoots,
                item.Result.OriginalPath,
                item.Result.NewPath,
                item.Result.OutputRoot,
                item.SourceSha256,
                item.Result.MediaType,
                item.Result.UnitId,
                item.Result.ConflictResolution,
                item.Result.ExistingDestinationSha256,
                item.Result.ReviewedSourceSha256
            });
        }

        return HashOperations(document, item => new
        {
            item.Result.OriginalPath,
            item.Result.NewPath,
            item.SourceSha256,
            item.Result.MediaType,
            item.Result.UnitId,
            item.Result.ConflictResolution,
            item.Result.ExistingDestinationSha256,
            item.Result.ReviewedSourceSha256
        });
    }

    private static string HashOperations<TItem>(
        ReviewedPlanDocument document,
        Func<ReviewedPlanItem, TItem> describe) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            document.SchemaVersion,
            document.PlanId,
            document.OutputRoot,
            document.Action,
            Items = document.Items.Select(describe)
        })));

    private static FileOrganizationPlan FreezePlan(FileOrganizationPlan plan)
    {
        var items = plan.Items
            .Select(item => item with
            {
                Warnings = Array.AsReadOnly(item.Warnings.ToArray()),
                Candidates = item.Candidates is null
                    ? null
                    : Array.AsReadOnly(item.Candidates.ToArray())
            })
            .ToArray();
        return plan with { Items = Array.AsReadOnly(items) };
    }

    /// <summary>
    /// Revalidates and applies a portable plan without rematching or reformatting.
    /// </summary>
    /// <param name="planPath">Saved plan file path.</param>
    /// <param name="organizationService">Existing reviewed-plan executor.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Execution results from the existing apply workflow.</returns>
    public async Task<IReadOnlyList<FileOrganizationResult>> ApplyAsync(
        string planPath,
        IFileOrganizationService organizationService,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(organizationService);
        var loaded = await LoadWithFingerprintsAsync(planPath, ct).ConfigureAwait(false);
        using var registration = _executionGuard.Register(loaded.Plan, loaded.SourceHashes);
        return await organizationService
            .ApplyAsync(loaded.Plan, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the exact plan and source fingerprints retained by a loaded handle.
    /// </summary>
    /// <param name="reviewedPlan">Handle returned by <see cref="LoadHandleAsync"/>.</param>
    /// <param name="organizationService">Existing reviewed-plan executor.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Execution results from the existing apply workflow.</returns>
    public async Task<IReadOnlyList<FileOrganizationResult>> ApplyAsync(
        ReviewedPlanHandle reviewedPlan,
        IFileOrganizationService organizationService,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reviewedPlan);
        ArgumentNullException.ThrowIfNull(organizationService);
        if (!ReferenceEquals(reviewedPlan.Owner, this))
        {
            throw new ArgumentException(
                "The reviewed plan handle was created by another plan service.",
                nameof(reviewedPlan));
        }

        using var registration = _executionGuard.Register(
            reviewedPlan.Plan,
            reviewedPlan.SourceHashes);
        return await organizationService
            .ApplyAsync(reviewedPlan.Plan, ct)
            .ConfigureAwait(false);
    }

    private static void ValidatePlanShape(FileOrganizationPlan plan)
    {
        if (plan.Id == Guid.Empty)
            throw new ReviewedPlanValidationException("Reviewed plan identity cannot be empty.");
        if (!Enum.IsDefined(plan.Action))
            throw new ReviewedPlanValidationException($"Unsupported rename action: {plan.Action}.");
        if (plan.Items.Count == 0)
            throw new ReviewedPlanValidationException("Reviewed plan contains no items.");
        foreach (var root in plan.Items.Select(plan.RootFor).Append(plan.OutputRoot).Distinct())
        {
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
                throw new ReviewedPlanValidationException("Reviewed plan output root must be absolute.");
            if (HasReparsePoint(root))
            {
                throw new ReviewedPlanValidationException(
                    $"Reviewed output root traverses a symbolic link or reparse point: {root}");
            }
        }

        if (plan.CleanupRoots?.Any(root =>
                string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) == true)
        {
            throw new ReviewedPlanValidationException("Reviewed plan cleanup folders must be absolute.");
        }

        for (var index = 0; index < plan.Items.Count; index++)
        {
            var item = plan.Items[index];
            for (var previousIndex = 0; previousIndex < index; previousIndex++)
            {
                var previous = plan.Items[previousIndex];
                if (DestinationPathSafety.PathsReferToSameLocation(
                        item.OriginalPath,
                        previous.OriginalPath))
                {
                    throw new ReviewedPlanValidationException(
                        $"Reviewed plan contains duplicate source: {item.OriginalPath}");
                }

                if (!string.IsNullOrWhiteSpace(item.NewPath) &&
                    !string.IsNullOrWhiteSpace(previous.NewPath) &&
                    DestinationPathSafety.PathsReferToSameLocation(
                        item.NewPath,
                        previous.NewPath))
                {
                    throw new ReviewedPlanValidationException(
                        $"Reviewed plan contains duplicate destination: {item.NewPath}");
                }
            }
        }
    }

    private static void ValidatePlanItem(
        FileOrganizationPlan plan,
        FileOrganizationResult item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.Success || string.IsNullOrWhiteSpace(item.NewPath))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed plan contains an unapproved item: {item.OriginalPath}");
        }

        if (item.Candidates is { Count: > 1 })
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed plan contains ambiguous candidate evidence: {item.OriginalPath}");
        }

        if (!Path.IsPathFullyQualified(item.OriginalPath) ||
            !Path.IsPathFullyQualified(item.NewPath))
        {
            throw new ReviewedPlanValidationException(
                "Reviewed plan source and destination paths must be absolute.");
        }

        if (HasReparsePoint(item.OriginalPath))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed source traverses a symbolic link or reparse point: {item.OriginalPath}");
        }

        if (!DestinationPathSafety.TryValidateDestination(
                plan.RootFor(item),
                item.NewPath,
                out var error))
        {
            throw new ReviewedPlanValidationException(error);
        }

        if (item.ConflictResolution == ConflictResolution.Replace)
        {
            if (string.IsNullOrWhiteSpace(item.ExistingDestinationSha256) ||
                item.ExistingDestinationSha256.Length != 64 ||
                string.IsNullOrWhiteSpace(item.ReviewedSourceSha256) ||
                item.ReviewedSourceSha256.Length != 64)
            {
                throw new ReviewedPlanValidationException(
                    $"Reviewed replacement fingerprint is missing for {item.OriginalPath} or {item.NewPath}.");
            }
        }
        else if (File.Exists(item.NewPath))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed destination is now occupied: {item.NewPath}");
        }
    }

    private async Task ValidateOccupiedDestinationAsync(
        FileOrganizationResult item,
        CancellationToken ct)
    {
        if (!File.Exists(item.NewPath))
        {
            if (item.ConflictResolution == ConflictResolution.Replace)
                throw new ReviewedPlanValidationException(
                    $"Reviewed replacement destination is now missing: {item.NewPath}");
            return;
        }

        if (item.ConflictResolution != ConflictResolution.Replace ||
            string.IsNullOrWhiteSpace(item.ExistingDestinationSha256))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed destination is now occupied: {item.NewPath}");
        }

        var currentHash = await _checksumService
            .ComputeAsync(item.NewPath!, ChecksumAlgorithm.Sha256, ct: ct)
            .ConfigureAwait(false);
        if (!string.Equals(
                currentHash,
                item.ExistingDestinationSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed replacement destination changed: {item.NewPath}");
        }
    }

    private static void ValidateSchema(JsonElement root)
    {
        var document = ValidateObject(
            root,
            "$",
            ["schemaVersion", "planId", "outputRoot", "action", "items"],
            ["operationsSha256", "cleanupRoots"]);

        RequireNonNull(document, "$", "schemaVersion");
        RequireNonNull(document, "$", "planId");
        RequireNonNull(document, "$", "outputRoot");
        RequireNonNull(document, "$", "action");
        RequireNonNull(document, "$", "items");
        var version = document["schemaVersion"].ValueKind == JsonValueKind.Number &&
            document["schemaVersion"].TryGetInt32(out var parsedVersion) ? parsedVersion : 0;
        var extended = version == _extendedSchemaVersion;
        if (!extended && document.ContainsKey("cleanupRoots"))
            throw InvalidSchema("$", "contains unknown or case-variant property 'cleanupRoots'");
        if (version == 1 && document.ContainsKey("operationsSha256"))
            throw InvalidSchema("$", "legacy plans cannot contain operationsSha256");

        if (document["items"].ValueKind != JsonValueKind.Array)
            throw InvalidSchema("$.items", "must be an array");

        var index = 0;
        foreach (var itemElement in document["items"].EnumerateArray())
        {
            var itemPath = $"$.items[{index}]";
            var item = ValidateObject(
                itemElement,
                itemPath,
                ["result", "sourceSha256"]);
            RequireNonNull(item, itemPath, "result");
            RequireNonNull(item, itemPath, "sourceSha256");

            var resultPath = $"{itemPath}.result";
            var result = ValidateObject(
                item["result"],
                resultPath,
                [
                    "originalPath",
                    "newPath",
                    "matchConfidence",
                    "mediaType",
                    "warnings",
                    "success"
                ],
                [
                    .. extended ? new[] { "outputRoot" } : [],
                    "identity",
                    "unitId",
                    "conflictResolution",
                    "existingDestinationSha256",
                    "reviewedSourceSha256"
                ]);
            foreach (var property in new[]
            {
                "originalPath",
                "newPath",
                "matchConfidence",
                "mediaType",
                "success"
            })
            {
                RequireNonNull(result, resultPath, property);
            }

            if (result.TryGetValue("identity", out var identityElement) &&
                identityElement.ValueKind != JsonValueKind.Null)
            {
                var identityPath = $"{resultPath}.identity";
                var identity = ValidateObject(
                    identityElement,
                    identityPath,
                    ["mediaType", "title", "providerSource", "displayText"],
                    [
                        "year",
                        "season",
                        "episodeNumber",
                        "episodeTitle",
                        "providerId",
                        "providerKey",
                        "endEpisode",
                        "confidence",
                        "externalIds"
                    ]);
                RequireNonNull(identity, identityPath, "mediaType");
                RequireNonNull(identity, identityPath, "title");
                RequireNonNull(identity, identityPath, "providerSource");
                RequireNonNull(identity, identityPath, "displayText");
            }

            index++;
        }
    }

    private static Dictionary<string, JsonElement> ValidateObject(
        JsonElement element,
        string path,
        IReadOnlyCollection<string> required,
        IReadOnlyCollection<string>? optional = null)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw InvalidSchema(path, "must be an object");

        var allowed = required
            .Concat(optional ?? [])
            .ToHashSet(StringComparer.Ordinal);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name))
                throw InvalidSchema(path, $"contains duplicate or case-variant property '{property.Name}'");

            if (!allowed.Contains(property.Name))
            {
                throw InvalidSchema(
                    path,
                    $"contains unknown or case-variant property '{property.Name}'");
            }

            values.Add(property.Name, property.Value);
        }

        foreach (var property in required)
        {
            if (!values.ContainsKey(property))
                throw InvalidSchema(path, $"is missing required property '{property}'");
        }

        return values;
    }

    private static void RequireNonNull(
        IReadOnlyDictionary<string, JsonElement> properties,
        string path,
        string property)
    {
        if (properties[property].ValueKind == JsonValueKind.Null)
            throw InvalidSchema(path, $"property '{property}' cannot be null");
    }

    private static ReviewedPlanValidationException InvalidSchema(
        string path,
        string message) =>
        new($"The reviewed plan JSON is invalid at {path}: {message}.");

    private static bool HasReparsePoint(string path)
    {
        var current = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(current))
            return false;

        var remainder = Path.GetFullPath(path)[current.Length..];
        foreach (var segment in remainder.Split(
                     Path.DirectorySeparatorChar,
                     Path.AltDirectorySeparatorChar))
        {
            if (string.IsNullOrWhiteSpace(segment))
                continue;

            current = Path.Combine(current, segment);
            if (Directory.Exists(current) || File.Exists(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
        }

        return false;
    }

    private sealed record ReviewedPlanDocument(
        int SchemaVersion,
        Guid PlanId,
        string OutputRoot,
        RenameAction Action,
        IReadOnlyList<ReviewedPlanItem> Items,
        string? OperationsSha256 = null,
        IReadOnlyList<string>? CleanupRoots = null);

    private sealed record ReviewedPlanItem(
        FileOrganizationResult Result,
        string SourceSha256);

    private sealed record ValidatedReviewedPlan(
        FileOrganizationPlan Plan,
        IReadOnlyDictionary<string, string> SourceHashes);
}

/// <summary>
/// An immutable snapshot of one validated reviewed plan and its source fingerprints.
/// </summary>
public sealed class ReviewedPlanHandle
{
    internal ReviewedPlanHandle(
        ReviewedPlanService owner,
        FileOrganizationPlan plan,
        IReadOnlyDictionary<string, string> sourceHashes)
    {
        Owner = owner;
        Plan = plan;
        SourceHashes = new Dictionary<string, string>(
            sourceHashes,
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
    }

    /// <summary>Gets the stable reviewed plan identifier.</summary>
    public Guid Id => Plan.Id;

    /// <summary>Gets the exact reviewed output root.</summary>
    public string OutputRoot => Plan.OutputRoot;

    /// <summary>Gets the exact reviewed file action.</summary>
    public RenameAction Action => Plan.Action;

    /// <summary>Gets immutable reviewed items in their exact application order.</summary>
    public IReadOnlyList<FileOrganizationResult> Items => Plan.Items;

    internal ReviewedPlanService Owner { get; }

    internal FileOrganizationPlan Plan { get; }

    internal IReadOnlyDictionary<string, string> SourceHashes { get; }
}

/// <summary>
/// Indicates that a portable reviewed plan cannot be safely saved or applied.
/// </summary>
public sealed class ReviewedPlanValidationException : IOException
{
    /// <summary>Initializes a new validation exception.</summary>
    public ReviewedPlanValidationException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new validation exception with an underlying cause.</summary>
    public ReviewedPlanValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
