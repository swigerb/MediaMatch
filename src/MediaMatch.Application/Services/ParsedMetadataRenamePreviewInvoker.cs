using MediaMatch.Application.Detection;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

namespace MediaMatch.Application.Services;

/// <summary>Invokes the shared parsed-metadata preview contract for command hosts.</summary>
public static class ParsedMetadataRenamePreviewInvoker
{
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
        var errors = RenamePathTransformer.ValidateReplacementRules(
            options.ReplacementsBefore);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"--replace-before: {string.Join(" ", errors)}");
        }
    }
}
