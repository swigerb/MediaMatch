using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;

namespace MediaMatch.Application.Services;

public static class ReviewedPlanConfirmation
{
    public static string Prompt(
        Guid planId,
        RenameAction action,
        IReadOnlyList<FileOrganizationResult> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var sample = items.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.NewPath));
        var sampleText = sample is null
            ? string.Empty
            : $" First: {Path.GetFileName(sample.OriginalPath)} -> " +
              $"{Path.GetFileName(sample.NewPath)}.";
        return $"Apply {action.ToString().ToLowerInvariant()} to {items.Count} file(s) " +
            $"from reviewed plan {planId:N}?{sampleText}";
    }
}
