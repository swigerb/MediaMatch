using System.Globalization;
using MediaMatch.Application.Matching;
using MediaMatch.Core.Models;

namespace MediaMatch.Commands;

public static class CommandCandidatePresentation
{
    public static async Task<MatchSelection?> SelectAsync(
        ICommandInteraction interaction,
        string path,
        IReadOnlyList<MatchIdentity> candidates,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
            return null;

        var selected = await interaction.SelectAsync(
            $"Select the exact match for {Path.GetFileName(path)}.",
            candidates.Select((item, index) => Create(index, item)).ToArray(),
            ct).ConfigureAwait(false);
        if (!int.TryParse(selected, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index < 0 || index >= candidates.Count)
            return null;

        var identity = candidates[index];
        return string.IsNullOrWhiteSpace(identity.ProviderId)
            ? new MatchSelection(identity.ProviderSource, candidateIndex: index + 1)
            : MatchSelection.FromIdentity(identity);
    }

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
