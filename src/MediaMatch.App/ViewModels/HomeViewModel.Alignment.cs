using MediaMatch.Application.Matching;
using MediaMatch.Application.Pipeline;
using MediaMatch.Application.Services;
using MediaMatch.App.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using Microsoft.Extensions.Logging;

namespace MediaMatch.App.ViewModels;

/// <summary>The side of a paired row that moves while the other side keeps its order.</summary>
public enum AlignmentSide
{
    Source,
    Episode
}

/// <summary>One episode sent to Rename. Equal labels stay separate because each target has its own key.</summary>
internal sealed class EpisodeTarget(Episode episode)
{
    public Episode Episode { get; } = episode;
    public string Key { get; } = Guid.NewGuid().ToString("D");
    public string SeriesName => Episode.SeriesName;
    public string Label { get; } =
        $"S{episode.Season:00}E{episode.EpisodeNumber:00}" +
        (episode.EndEpisode is { } end && end > episode.EpisodeNumber ? $"-E{end:00}" : string.Empty) +
        (string.IsNullOrWhiteSpace(episode.Title) ? string.Empty : $" · {episode.Title}");
}

/// <summary>Independent order of files and episodes after a handoff from the Episodes panel.</summary>
public partial class HomeViewModel
{
    private EpisodeAlignment? _shownAlignment;

    // Slot n pairs the nth file with the nth episode. Either side can be empty, never both.
    private sealed record EpisodeAlignment(EpisodesRenameHandoffEventArgs Handoff, List<AlignmentSlot> Slots);

    private sealed record AlignmentSlot(FileItemViewModel? Source, EpisodeTarget? Target);

    private EpisodeAlignment? CreateAlignment(EpisodesRenameHandoffEventArgs? handoff, FileOrganizationPlan plan)
    {
        if (handoff is null) return null;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var handedOff = handoff.LoadedFiles.ToHashSet(comparer);
        var remaining = handoff.Episodes.ToList();
        var slots = new List<AlignmentSlot>();
        foreach (var source in OriginalFiles.Where(row =>
                     handedOff.Contains(row.FilePath) &&
                     CompanionFileMatcher.FindOwningPrimary(row.FilePath, []) is not null))
        {
            var item = plan.Items.FirstOrDefault(entry => comparer.Equals(entry.OriginalPath, source.FilePath));
            var episode = item is null ? null : FindHandedOffEpisode(item, handoff.Episodes);
            slots.Add(new AlignmentSlot(source, episode is null ? null : new EpisodeTarget(episode)));
            if (episode is not null)
            {
                remaining.RemoveAll(entry =>
                    entry.Season == episode.Season &&
                    entry.EpisodeNumber >= episode.EpisodeNumber &&
                    entry.EpisodeNumber <= (episode.EndEpisode ?? episode.EpisodeNumber));
            }
        }

        slots.AddRange(remaining.Select(episode => new AlignmentSlot(null, new EpisodeTarget(episode))));
        return new EpisodeAlignment(handoff, slots);
    }

    private static Episode? FindHandedOffEpisode(FileOrganizationResult item, IReadOnlyList<Episode> episodes)
    {
        if (item.Identity is not { Season: { } season, EpisodeNumber: { } number } identity)
            return EpisodeIdentityHint.Parse(item.OriginalPath).Match(episodes);
        var episode = episodes.FirstOrDefault(entry => entry.Season == season && entry.EpisodeNumber == number);
        return episode is not null && identity.EndEpisode > number
            ? episode with { EndEpisode = identity.EndEpisode, Title = identity.EpisodeTitle ?? episode.Title }
            : episode;
    }

    // Whole-row moves and sorting reorder the files; each file then takes its episode along.
    private List<AlignmentSlot> GetAlignmentSlots()
    {
        if (_review?.Alignment is not { } alignment) return [];
        var bySource = alignment.Slots
            .Where(slot => slot.Source is not null)
            .ToDictionary(slot => slot.Source!);
        var sourced = OriginalFiles.Where(bySource.ContainsKey).Select(source => bySource[source]).ToList();
        return sourced.SequenceEqual(alignment.Slots.Where(slot => slot.Source is not null))
            ? alignment.Slots
            : [.. sourced, .. alignment.Slots.Where(slot => slot.Source is null)];
    }

    private void SyncAlignment()
    {
        if (ReferenceEquals(_shownAlignment, _review?.Alignment)) return;
        _shownAlignment = _review?.Alignment;
        SyncPairedReviewRows();
    }

    private void RemoveUnpairedEpisode(PairedReviewItemViewModel pair)
    {
        if (_review is not { Alignment: { } alignment } review) return;
        var label = pair.Episode!.Label;
        _review = review with
        {
            Alignment = alignment with
            {
                Slots = GetAlignmentSlots().Where(slot => !ReferenceEquals(slot.Target, pair.Episode)).ToList()
            }
        };
        NotifyReviewStateChanged();
        StatusMessage = UiText.Format("HomeEpisodeRemoved", label);
    }

    private static MatchingOptions CreateRematchOptions(Review review, string path) =>
        review.Alignment is { } alignment &&
        alignment.Slots.FirstOrDefault(slot =>
            slot.Source is not null && PathsReferToSameLocation(slot.Source.FilePath, path)) is { Target: { } target }
            ? CreatePreviewOptions(review.Input.Datasource, alignment.Handoff, target.Episode)
            : CreatePreviewOptions(review.Input.Datasource, handoff: null);

    /// <summary>Gets whether files and episodes can be reordered independently right now.</summary>
    public bool IsAligned => _review?.Alignment is not null;

    /// <summary>Returns the row one step above or below, or null at the ends of the aligned list.</summary>
    internal PairedReviewItemViewModel? GetAlignedNeighbour(PairedReviewItemViewModel pair, int offset)
    {
        var slots = GetAlignmentSlots();
        var index = FindSlot(slots, pair) + offset;
        return index < 0 || index >= slots.Count || FindSlot(slots, pair) < 0
            ? null
            : PairedReviewRows.FirstOrDefault(row => FindSlot(slots, row) == index);
    }

    /// <summary>Gets whether one side of a row can move to another row while the other side stays.</summary>
    internal bool CanMoveAligned(
        PairedReviewItemViewModel? pair,
        PairedReviewItemViewModel? destination,
        AlignmentSide side)
    {
        if (pair is null || destination is null || ReferenceEquals(pair, destination) ||
            !CanStart || !IsAllReviewFilter || !HasCurrentReview ||
            _previewService is not IOptionsRenamePreviewService)
        {
            return false;
        }

        var slots = GetAlignmentSlots();
        return FindSlot(slots, destination) >= 0 &&
            FindSlot(slots, pair) is >= 0 and var from &&
            (side == AlignmentSide.Source ? slots[from].Source is not null : slots[from].Target is not null);
    }

    private static int FindSlot(List<AlignmentSlot> slots, PairedReviewItemViewModel pair) =>
        slots.FindIndex(slot => pair.Source is not null
            ? ReferenceEquals(slot.Source, pair.Source)
            : pair.Episode is not null && slot.Source is null && ReferenceEquals(slot.Target, pair.Episode));

    /// <summary>
    /// Moves only the files or only the episodes and previews every changed pair again. Returns the key
    /// of the row that now holds the moved side, or null when nothing changed.
    /// </summary>
    internal async Task<string?> MoveAlignedAsync(
        PairedReviewItemViewModel pair,
        PairedReviewItemViewModel destination,
        AlignmentSide side)
    {
        if (!CanMoveAligned(pair, destination, side) ||
            _review is not { Alignment: { } alignment } review ||
            _previewService is not IOptionsRenamePreviewService previewService)
        {
            return null;
        }

        var before = GetAlignmentSlots();
        var from = FindSlot(before, pair);
        var to = FindSlot(before, destination);
        var sources = before.Select(slot => slot.Source).ToList();
        var targets = before.Select(slot => slot.Target).ToList();
        if (side == AlignmentSide.Source)
            MoveItem(sources, from, to);
        else
            MoveItem(targets, from, to);
        var after = sources.Zip(targets, (source, target) => new AlignmentSlot(source, target))
            .Where(slot => slot.Source is not null || slot.Target is not null)
            .ToList();
        var landed = new AlignmentSlot(sources[to], targets[to]);

        using var operation = BeginOperation(Work.Preview);
        var ct = operation.Token;
        try
        {
            StatusMessage = UiText.Format("HomePreparingEpisodePreview", alignment.Handoff.Series.Name);
            var configuration = review.Configuration;
            var changes = new List<(string Path, FileOrganizationResult? Preview)>();
            foreach (var slot in after.Where(slot => slot.Source is not null))
            {
                var old = before.First(entry => ReferenceEquals(entry.Source, slot.Source)).Target;
                var path = slot.Source!.FilePath;
                if (ReferenceEquals(old, slot.Target) && !SharesDestinationWithChange(path)) continue;
                if (slot.Target is null)
                {
                    changes.Add((path, null));
                    continue;
                }

                if (!configuration.Patterns.ContainsKey(path))
                {
                    configuration = configuration.With(
                        path,
                        await GetPreviewConfigurationAsync(new[] { path }, review.Input.Preset, ct, MediaType.TvSeries));
                }

                var plan = await previewService.PreviewPlanAsync(
                    new[] { path },
                    configuration.Patterns[path],
                    configuration.RootFor(path),
                    review.Input.Action,
                    CreatePreviewOptions(review.Input.Datasource, alignment.Handoff, slot.Target.Episode),
                    ct);
                ct.ThrowIfCancellationRequested();
                var preview = plan.Items.FirstOrDefault(item => PathsReferToSameLocation(item.OriginalPath, path)) ??
                    throw new InvalidOperationException(UiText.Get("HomeRematchSourceMissing")).Localized();
                changes.Add((path, configuration.ResolveDestination(preview)));
            }

            if (!operation.IsCurrent || !ReferenceEquals(_review, review) || !HasCurrentReview) return null;
            using var transition = new Transition(this);
            if (side == AlignmentSide.Source)
                ReorderSources(after);
            var (updated, resetPaths) = ReplaceAlignedUnits(review.Plan, changes, configuration.IncludeCompanions);
            var validated = ValidatePlanSafety(OrderPlanBySources(updated));
            _review = review with
            {
                Configuration = configuration,
                Plan = validated.Plan,
                Alignment = alignment with { Slots = after }
            };
            RefreshPreviewRows(validated.Plan, resetPaths);
            if (!operation.IsCurrent) return null;
            var name = landed.Source?.OriginalFileName;
            StatusMessage = (name, landed.Target) switch
            {
                (null, { } target) => UiText.Format("HomeEpisodeWithoutFile", target.Label),
                (not null, null) => UiText.Format("HomeFileWithoutEpisode", name),
                _ => UiText.Format("HomeEpisodePaired", name!, landed.Target!.Label)
            };
            NotifyReviewStateChanged();
            return PairedReviewRows.FirstOrDefault(row => landed.Source is not null
                ? ReferenceEquals(row.Source, landed.Source)
                : ReferenceEquals(row.Episode, landed.Target))?.Key;
        }
        catch (Exception) when (!operation.IsCurrent)
        {
            // A replacement owns feedback, and the reviewed pairs were not changed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reordering episodes failed for {SeriesName}", alignment.Handoff.Series.Name);
            StatusMessage = UiText.Format("HomeEpisodePreviewError", FailureText.Describe(ex));
            _notificationService?.ShowError(StatusMessage);
        }

        return null;

        // A conflict with a row that changes may be gone, so its other side needs a fresh preview too.
        bool SharesDestinationWithChange(string path)
        {
            var item = FindItem(review.Plan, path);
            return item is { Success: false, NewPath.Length: > 0 } && !IsSkipped(item) &&
                after.Any(slot => slot.Source is not null &&
                    !ReferenceEquals(
                        before.First(entry => ReferenceEquals(entry.Source, slot.Source)).Target, slot.Target) &&
                    FindItem(review.Plan, slot.Source.FilePath) is { NewPath.Length: > 0 } other &&
                    PathsReferToSameLocation(other.NewPath, item.NewPath));
        }
    }

    private static void MoveItem<T>(List<T> items, int from, int to)
    {
        var item = items[from];
        items.RemoveAt(from);
        items.Insert(to, item);
    }

    // Rows outside the handoff keep their positions.
    private void ReorderSources(List<AlignmentSlot> slots)
    {
        var ordered = slots.Where(slot => slot.Source is not null).Select(slot => slot.Source!).ToList();
        var aligned = ordered.ToHashSet();
        var next = 0;
        var desired = OriginalFiles.Select(row => aligned.Contains(row) ? ordered[next++] : row).ToList();
        for (var index = 0; index < desired.Count; index++)
        {
            if (!ReferenceEquals(OriginalFiles[index], desired[index]))
                OriginalFiles.Move(OriginalFiles.IndexOf(desired[index]), index);
        }
    }

    private static FileOrganizationResult? FindItem(FileOrganizationPlan plan, string path) =>
        plan.Items.FirstOrDefault(item => PathsReferToSameLocation(item.OriginalPath, path));

    private (FileOrganizationPlan Plan, HashSet<string> ResetPaths) ReplaceAlignedUnits(
        FileOrganizationPlan plan,
        List<(string Path, FileOrganizationResult? Preview)> changes,
        bool includeCompanions)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var resetPaths = new HashSet<string>(comparer);
        foreach (var (path, preview) in changes)
        {
            var primary = FindItem(plan, path);
            if (preview is null)
            {
                if (primary is null) continue;
                var paths = plan.Items.Select(item => item.OriginalPath).ToArray();
                plan = plan with
                {
                    Items = plan.Items.Where(item => primary.UnitId != Guid.Empty
                        ? item.UnitId != primary.UnitId
                        : !comparer.Equals(CompanionFileMatcher.FindOwningPrimary(item.OriginalPath, paths), path))
                        .ToList()
                };
                continue;
            }

            if (primary is null)
            {
                // The file, and companions the person added themselves, join the reviewed plan.
                primary = new FileOrganizationResult(path, null, 0, MediaType.TvSeries, [], Success: false);
                var added = OriginalFiles
                    .Select(row => row.FilePath)
                    .Where(file => FindItem(plan, file) is null &&
                        CompanionFileMatcher.FindOwningPrimary(file, new[] { path }) is { } owner &&
                        comparer.Equals(owner, Path.GetFullPath(path)) &&
                        !comparer.Equals(file, path))
                    .Select(file => primary with { OriginalPath = file });
                plan = plan with { Items = plan.Items.Append(primary).Concat(added).ToArray() };
            }

            var replaced = CompanionPlanBuilder.ReplaceReviewedUnit(plan, primary, preview, includeCompanions);
            plan = replaced.Plan;
            resetPaths.UnionWith(replaced.ResetPaths);
        }

        return (plan, resetPaths);
    }
}
