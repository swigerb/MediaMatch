using MediaMatch.Core.Providers;

namespace MediaMatch.Core.Models;

/// <summary>Normalized provider search input independent of a legacy provider API.</summary>
public sealed record MediaSearchQuery(
    string Title,
    MediaKinds Kind,
    int? Year = null,
    int? Season = null,
    int? Episode = null,
    int? AbsoluteEpisode = null,
    string? Language = null,
    ExternalIds? KnownIds = null);
