using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using MediaMatch.Core.Models;
using MediaMatch.Infrastructure.Providers;

namespace MediaMatch.Infrastructure.Caching;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(IReadOnlyList<SearchResult>))]
[JsonSerializable(typeof(IReadOnlyList<Episode>))]
[JsonSerializable(typeof(IReadOnlyList<Movie>))]
[JsonSerializable(typeof(IReadOnlyList<OmdbSeriesMatch>))]
[JsonSerializable(typeof(IReadOnlyList<Artwork>))]
[JsonSerializable(typeof(IReadOnlyList<MediaCandidate>))]
[JsonSerializable(typeof(JikanMetadataProvider.JikanEpisodeFetchResult))]
[JsonSerializable(typeof(MovieInfo))]
[JsonSerializable(typeof(SeriesInfo))]
[JsonSerializable(typeof(Dictionary<int, int>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(IReadOnlyList<WikidataMovieProvider.WikidataMovieMatch>))]
internal partial class MetadataCacheJsonSerializerContext : JsonSerializerContext
{
    public static JsonTypeInfo<T> GetTypeInfo<T>()
    {
        return (JsonTypeInfo<T>)(Default.GetTypeInfo(typeof(T))
            ?? throw new JsonException($"No source-generated JSON metadata for {typeof(T)}."));
    }
}
