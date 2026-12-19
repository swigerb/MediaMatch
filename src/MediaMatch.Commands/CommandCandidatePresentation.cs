using MediaMatch.Core.Models;

namespace MediaMatch.Commands;

public static class CommandCandidatePresentation
{
    public static CommandSelectionOption Create(
        int zeroBasedIndex,
        MatchIdentity candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var details = new List<string>();
        var provider = string.IsNullOrWhiteSpace(candidate.ProviderId)
            ? candidate.ProviderSource
            : $"{candidate.ProviderSource} #{candidate.ProviderId}";
        if (!string.IsNullOrWhiteSpace(provider))
            details.Add(provider);
        if (candidate.Year.HasValue)
            details.Add(candidate.Year.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(candidate.Network))
            details.Add(candidate.Network);
        if (!string.IsNullOrWhiteSpace(candidate.Country))
            details.Add(candidate.Country);
        if (!string.IsNullOrWhiteSpace(candidate.Status))
            details.Add(candidate.Status);
        if (!string.IsNullOrWhiteSpace(candidate.EpisodeTitle))
            details.Add(candidate.EpisodeTitle);
        var detail = details.Count == 0 ? null : string.Join(" | ", details);
        var label = $"{zeroBasedIndex + 1}. {candidate.DisplayText}";

        return new CommandSelectionOption(
            zeroBasedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            label,
            detail,
            candidate.PosterUrl,
            string.IsNullOrWhiteSpace(detail) ? label : $"{label}, {detail}");
    }

    public static string Display(CommandSelectionOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return string.IsNullOrWhiteSpace(option.Detail)
            ? option.Label
            : $"{option.Label} - {option.Detail}";
    }
}
