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
    private const int _currentSchemaVersion = 1;
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters =
        {
            new JsonStringEnumConverter()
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

        ValidatePlanShape(plan);
        var items = new List<ReviewedPlanItem>(plan.Items.Count);
        foreach (var item in plan.Items)
        {
            ct.ThrowIfCancellationRequested();
            ValidatePlanItem(plan, item);
            var sourceHash = await _checksumService
                .ComputeAsync(item.OriginalPath, ChecksumAlgorithm.Sha256, ct: ct)
                .ConfigureAwait(false);
            items.Add(new ReviewedPlanItem(item, sourceHash));
        }

        var fullPlanPath = Path.GetFullPath(planPath);
        var planDirectory = Path.GetDirectoryName(fullPlanPath);
        if (string.IsNullOrEmpty(planDirectory))
            throw new ReviewedPlanValidationException($"Plan path has no parent directory: {fullPlanPath}");

        Directory.CreateDirectory(planDirectory);
        if (File.Exists(fullPlanPath))
            throw new IOException($"Reviewed plan already exists: {fullPlanPath}");

        var document = new ReviewedPlanDocument(
            _currentSchemaVersion,
            plan.Id,
            plan.OutputRoot,
            plan.Action,
            items);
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

    private async Task<ValidatedReviewedPlan> LoadWithFingerprintsAsync(
        string planPath,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planPath);
        ct.ThrowIfCancellationRequested();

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
            document = await JsonSerializer.DeserializeAsync<ReviewedPlanDocument>(
                stream,
                _jsonOptions,
                ct).ConfigureAwait(false)
                ?? throw new ReviewedPlanValidationException("The reviewed plan is empty.");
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

        if (document.SchemaVersion != _currentSchemaVersion)
        {
            throw new ReviewedPlanValidationException(
                $"Unsupported reviewed plan schema version {document.SchemaVersion}.");
        }

        var plan = new FileOrganizationPlan(
            document.PlanId,
            document.OutputRoot,
            document.Action,
            document.Items.Select(item => item.Result).ToList());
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
        }

        var sourceHashes = document.Items.ToDictionary(
            item => item.Result.OriginalPath,
            item => item.SourceSha256,
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        return new ValidatedReviewedPlan(plan, sourceHashes);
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
        await _executionGuard.ValidateAsync(loaded.Plan, ct).ConfigureAwait(false);
        return await organizationService
            .ApplyAsync(loaded.Plan, ct)
            .ConfigureAwait(false);
    }

    private static void ValidatePlanShape(FileOrganizationPlan plan)
    {
        if (plan.Id == Guid.Empty)
            throw new ReviewedPlanValidationException("Reviewed plan identity cannot be empty.");
        if (string.IsNullOrWhiteSpace(plan.OutputRoot) || !Path.IsPathFullyQualified(plan.OutputRoot))
            throw new ReviewedPlanValidationException("Reviewed plan output root must be absolute.");
        if (!Enum.IsDefined(plan.Action))
            throw new ReviewedPlanValidationException($"Unsupported rename action: {plan.Action}.");
        if (plan.Items.Count == 0)
            throw new ReviewedPlanValidationException("Reviewed plan contains no items.");
        if (HasReparsePoint(plan.OutputRoot))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed output root traverses a symbolic link or reparse point: {plan.OutputRoot}");
        }

        var pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var originalPaths = new HashSet<string>(pathComparer);
        var destinationPaths = new HashSet<string>(pathComparer);
        foreach (var item in plan.Items)
        {
            if (!originalPaths.Add(NormalizePath(item.OriginalPath)))
            {
                throw new ReviewedPlanValidationException(
                    $"Reviewed plan contains duplicate source: {item.OriginalPath}");
            }

            if (!string.IsNullOrWhiteSpace(item.NewPath) &&
                !destinationPaths.Add(NormalizePath(item.NewPath)))
            {
                throw new ReviewedPlanValidationException(
                    $"Reviewed plan contains duplicate destination: {item.NewPath}");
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
                plan.OutputRoot,
                item.NewPath,
                out var error))
        {
            throw new ReviewedPlanValidationException(error);
        }

        if (File.Exists(item.NewPath))
        {
            throw new ReviewedPlanValidationException(
                $"Reviewed destination is now occupied: {item.NewPath}");
        }
    }

    private static string NormalizePath(string path) =>
        Path.GetFullPath(path);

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
        IReadOnlyList<ReviewedPlanItem> Items);

    private sealed record ReviewedPlanItem(
        FileOrganizationResult Result,
        string SourceSha256);

    private sealed record ValidatedReviewedPlan(
        FileOrganizationPlan Plan,
        IReadOnlyDictionary<string, string> SourceHashes);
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
