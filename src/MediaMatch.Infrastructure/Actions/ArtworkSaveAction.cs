using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Post-process action that saves a TMDb poster or background with the name that Plex, Jellyfin and
/// Kodi look for. A picture that is already there, under any name they accept, stays as it is.
/// </summary>
public sealed class ArtworkSaveAction : IPostProcessAction
{
    /// <summary>The action that saves posters.</summary>
    public const string PosterName = "poster";

    /// <summary>The action that saves backgrounds.</summary>
    public const string BackgroundName = "background";

    private static readonly string[] _posterNames = ["poster", "folder", "cover", "default", "movie", "show"];
    private static readonly string[] _backgroundNames = ["fanart", "backdrop", "background", "art"];

    private static readonly byte[] _jpegStart = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] _pngStart = [0x89, 0x50, 0x4E, 0x47];

    private readonly ArtworkType _type;
    private readonly IArtworkProvider _artwork;
    private readonly MediaMatchHttpClient _http;
    private readonly IAddedFileWriter _files;
    private readonly ILogger<ArtworkSaveAction> _logger;

    /// <inheritdoc />
    public string Name => _type is ArtworkType.Poster ? PosterName : BackgroundName;

    /// <inheritdoc />
    public bool IsAvailable => _artwork.IsConfigured;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArtworkSaveAction"/> class.
    /// </summary>
    /// <param name="type">The artwork to save: <see cref="ArtworkType.Poster"/> or <see cref="ArtworkType.Fanart"/>.</param>
    /// <param name="artwork">Finds the pictures.</param>
    /// <param name="http">Downloads the pictures.</param>
    /// <param name="files">Adds the pictures without replacing others.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public ArtworkSaveAction(
        ArtworkType type,
        IArtworkProvider artwork,
        MediaMatchHttpClient http,
        IAddedFileWriter files,
        ILogger<ArtworkSaveAction>? logger = null)
    {
        if (type is not (ArtworkType.Poster or ArtworkType.Fanart))
            throw new ArgumentOutOfRangeException(nameof(type));

        _type = type;
        _artwork = artwork;
        _http = http;
        _files = files;
        _logger = logger ?? NullLogger<ArtworkSaveAction>.Instance;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(FileOrganizationResult result, CancellationToken ct = default)
    {
        var videoPath = Path.GetFullPath(result.NewPath ?? result.OriginalPath);
        if (result.Identity is not { } identity || VideoFolder.IsCompanion(videoPath))
            return;

        var isSeries = VideoFolder.IsSeries(identity);
        if (!isSeries && identity.MediaType is not MediaType.Movie)
            return;

        if (FindFreeName(videoPath, identity, isSeries) is not { } destination)
            return;

        var tmdbId = await _artwork.FindTmdbIdAsync(VideoFolder.GetIds(identity), isSeries, ct).ConfigureAwait(false);
        if (tmdbId is null)
        {
            _logger.LogWarning("No {Name} saved because TMDb doesn't know {Title}", Name, identity.Title);
            return;
        }

        var artwork = isSeries
            ? await _artwork.GetArtworkAsync(tmdbId.Value, _type, ct).ConfigureAwait(false)
            : await _artwork.GetMovieArtworkAsync(tmdbId.Value, _type, ct).ConfigureAwait(false);
        var picture = artwork.FirstOrDefault(item =>
            Path.GetExtension(item.Url).ToLowerInvariant() is ".jpg" or ".png");
        if (picture is null)
        {
            _logger.LogWarning("TMDb has no {Name} for {Title}", Name, identity.Title);
            return;
        }

        destination += Path.GetExtension(picture.Url).ToLowerInvariant();
        var outcome = await _files
            .AddAsync(
                result,
                destination,
                (temporaryPath, token) => DownloadAsync(picture.Url, temporaryPath, token),
                ct)
            .ConfigureAwait(false);
        if (outcome is AddedFileOutcome.NotCreated)
            throw new PostProcessActionException($"TMDB sent something that isn't a picture, so no {Name} was saved.");
        if (outcome is AddedFileOutcome.Added)
            _logger.LogInformation("Saved {Name}: {Path}", Name, destination);
    }

    // Returns the path without an extension, or null when nothing should be saved.
    private string? FindFreeName(string videoPath, MatchIdentity identity, bool isSeries)
    {
        var generic = _type is ArtworkType.Poster ? _posterNames : _backgroundNames;
        var ownFolder = VideoFolder.FindOwnFolder(videoPath, identity);
        if (ownFolder is null && isSeries)
        {
            _logger.LogWarning(
                "No {Name} saved because no folder above {Path} is named after the show", Name, videoPath);
            return null;
        }

        if (ownFolder is not null && VideoFolder.HasPicture(ownFolder, generic))
            return null;
        if (isSeries)
            return Path.Combine(ownFolder!, generic[0]);

        // The name of the video keeps the picture with the right movie, also in a shared folder.
        var folder = Path.GetDirectoryName(videoPath)!;
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        return VideoFolder.HasPicture(folder, generic.Select(name => $"{baseName}-{name}"))
            ? null
            : Path.Combine(folder, $"{baseName}-{generic[0]}");
    }

    private async Task<bool> DownloadAsync(string url, string path, CancellationToken ct)
    {
        await using var content = await _http
            .GetStreamAsync(url, HttpResponseLimits.Picture, ct).ConfigureAwait(false);
        if (content is null)
            return false;

        // An error page must not be saved as a picture.
        var start = new byte[4];
        var length = await content
            .ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct)
            .ConfigureAwait(false);
        var isPicture = length == start.Length &&
            (start.AsSpan().StartsWith(_jpegStart) || start.AsSpan().StartsWith(_pngStart));
        if (!isPicture)
            return false;

        content.Position = 0;
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await content.CopyToAsync(file, ct).ConfigureAwait(false);
        return true;
    }
}
