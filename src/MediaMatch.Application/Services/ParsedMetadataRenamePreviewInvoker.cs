using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Services;

/// <summary>Invokes the shared parsed-metadata preview contract for command hosts.</summary>
public static class ParsedMetadataRenamePreviewInvoker
{
    /// <summary>Previews a rename through the shared operation-options contract.</summary>
    public static async Task<FileOrganizationPlan> PreviewPlanAsync(
        IRenamePreviewService previewService,
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        MatchingOptions options,
        CancellationToken ct = default)
    {
        Validate(options);
        if (previewService is IOptionsRenamePreviewService operationPreview)
        {
            var plan = await operationPreview.PreviewPlanAsync(
                filePaths,
                renamePattern,
                outputRoot,
                action,
                options,
                ct).ConfigureAwait(false);
            return LimitCandidates(plan, options.MaxCandidates);
        }

        if (options.Selection is not null ||
            options.Datasource is not null)
        {
            throw new InvalidOperationException(
                "Operation-scoped matching options are unavailable for this rename preview service.");
        }

        var legacyPlan = await PreviewPlanAsync(
                previewService,
                filePaths,
                renamePattern,
                outputRoot,
                action,
                options.ParsedMetadata,
                ct)
            .ConfigureAwait(false);
        return LimitCandidates(legacyPlan, options.MaxCandidates);
    }

    /// <summary>Previews one selected operation through the shared options contract.</summary>
    public static async Task<FileOrganizationResult> PreviewSelectedAsync(
        IRenamePreviewService previewService,
        string filePath,
        string renamePattern,
        string outputRoot,
        MatchingOptions options,
        CancellationToken ct = default)
    {
        Validate(options);
        if (options.Selection is null)
            throw new ArgumentException("An explicit provider selection is required.", nameof(options));

        if (previewService is IOptionsRenamePreviewService operationPreview)
        {
            var plan = await operationPreview
                .PreviewPlanAsync(
                    [filePath],
                    renamePattern,
                    outputRoot,
                    RenameAction.Move,
                    options,
                    ct)
                .ConfigureAwait(false);
            return LimitCandidates(plan, options.MaxCandidates).Items.FirstOrDefault(item =>
                       string.Equals(
                           item.OriginalPath,
                           filePath,
                           OperatingSystem.IsWindows()
                               ? StringComparison.OrdinalIgnoreCase
                               : StringComparison.Ordinal))
                ?? throw new InvalidOperationException(
                    "The selected provider preview did not contain the source file.");
        }

        if (options.Datasource is not null ||
            previewService is not IMatchSelectionPreviewService selectedPreview)
        {
            throw new InvalidOperationException(
                "Operation-scoped matching options are unavailable for this rename preview service.");
        }

        var legacyResult = await PreviewSelectedAsync(
                selectedPreview,
                filePath,
                options.Selection,
                renamePattern,
                outputRoot,
                options.ParsedMetadata,
                ct)
            .ConfigureAwait(false);
        return LimitCandidates(legacyResult, options.MaxCandidates);
    }

    /// <summary>Previews automatic matching with parsed metadata replacements.</summary>
    public static Task<FileOrganizationPlan> PreviewPlanAsync(
        IRenamePreviewService previewService,
        IReadOnlyList<string> filePaths,
        string renamePattern,
        string outputRoot,
        RenameAction action,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default)
    {
        Validate(options);
        if (!options.HasReplacements)
        {
            return previewService.PreviewPlanAsync(
                filePaths,
                renamePattern,
                outputRoot,
                action,
                ct);
        }

        if (previewService is not IParsedMetadataRenamePreviewService parsed)
        {
            throw new InvalidOperationException(
                "Parsed metadata replacements are unavailable for this rename preview service.");
        }

        return parsed.PreviewPlanAsync(
            filePaths,
            renamePattern,
            outputRoot,
            action,
            options,
            ct);
    }

    /// <summary>Previews selected matching with parsed metadata replacements.</summary>
    public static Task<FileOrganizationResult> PreviewSelectedAsync(
        IMatchSelectionPreviewService previewService,
        string filePath,
        MatchSelection selection,
        string renamePattern,
        string outputRoot,
        ParsedMetadataTransformOptions options,
        CancellationToken ct = default)
    {
        Validate(options);
        if (!options.HasReplacements)
        {
            return previewService.PreviewSelectedAsync(
                filePath,
                selection,
                renamePattern,
                outputRoot,
                ct);
        }

        if (previewService is not IParsedMetadataRenamePreviewService parsed)
        {
            throw new InvalidOperationException(
                "Parsed metadata replacements are unavailable for this rename preview service.");
        }

        return parsed.PreviewSelectedAsync(
            filePath,
            selection,
            renamePattern,
            outputRoot,
            options,
            ct);
    }

    private static void Validate(ParsedMetadataTransformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = RenamePathTransformer.ValidateReplacementRulePairs(
            options.ReplacementRulesBefore);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"--replace-before: {string.Join(" ", errors)}");
        }
    }

    private static void Validate(MatchingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options.ParsedMetadata);
        if (options.MaxCandidates < 1)
            throw new InvalidOperationException("--hits must be at least 1.");
    }

    private static FileOrganizationPlan LimitCandidates(
        FileOrganizationPlan plan,
        int? maxCandidates)
    {
        if (maxCandidates is null)
            return plan;
        return plan with
        {
            Items = plan.Items
                .Select(item => LimitCandidates(item, maxCandidates))
                .ToArray()
        };
    }

    private static FileOrganizationResult LimitCandidates(
        FileOrganizationResult result,
        int? maxCandidates)
    {
        if (maxCandidates is null ||
            result.Candidates is not { Count: > 0 })
        {
            return result;
        }

        return result with
        {
            Candidates = result.Candidates.Take(maxCandidates.Value).ToArray()
        };
    }
}
