namespace MediaMatch.Core.Configuration;

/// <summary>Turns what a user types or pastes into the base address of a media server.</summary>
public static class MediaServerAddress
{
    /// <summary>
    /// Adds a missing <c>http://</c> and removes the web page part of an address copied from a browser,
    /// such as <c>/web/index.html#!/home</c>. A base path such as <c>/jellyfin</c> is kept.
    /// </summary>
    /// <param name="value">The address as typed.</param>
    /// <param name="address">The normalized address without a trailing slash.</param>
    /// <returns><see langword="false"/> if the value is not an HTTP address.</returns>
    public static bool TryNormalize(string? value, out string address)
    {
        address = string.Empty;
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return false;

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.Host.Length == 0 ||
            uri.UserInfo.Length > 0)
        {
            return false;
        }

        var path = uri.AbsolutePath;
        if ((path + "/").IndexOf("/web/", StringComparison.OrdinalIgnoreCase) is >= 0 and var web)
            path = path[..web];
        address = uri.GetLeftPart(UriPartial.Authority) + path.TrimEnd('/');
        return true;
    }
}
