namespace MediaMatch.App.Services;

public static class ThumbnailUriPolicy
{
    public static bool TryCreateHttpUri(string? value, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            candidate is not { IsAbsoluteUri: true } ||
            string.IsNullOrWhiteSpace(candidate.Host) ||
            (candidate.Scheme != Uri.UriSchemeHttp &&
             candidate.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        uri = candidate;
        return true;
    }
}
