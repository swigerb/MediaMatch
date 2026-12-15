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
        if (!string.IsNullOrWhiteSpace(candidate.Network))
            details.Add(candidate.Network);
        if (!string.IsNullOrWhiteSpace(candidate.Country))
            details.Add(candidate.Country);

        return new CommandSelectionOption(
            zeroBasedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"{zeroBasedIndex + 1}. {candidate.DisplayText}",
            details.Count == 0 ? null : string.Join(" | ", details));
    }

    public static string Display(CommandSelectionOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return string.IsNullOrWhiteSpace(option.Detail)
            ? option.Label
            : $"{option.Label} - {option.Detail}";
    }
}
