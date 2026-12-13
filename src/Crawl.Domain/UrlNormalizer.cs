namespace Crawl.Domain;

public static class UrlNormalizer
{
    public const int MaxUrlLength = 2048;

    /// <summary>
    /// Returns the canonical absolute http(s) URL for <paramref name="href"/>, or null if the link must be ignored.
    /// </summary>
    public static string? Normalize(string href, Uri? baseUri = null)
    {
        Uri? uri;
        var parsed = baseUri is null
            ? Uri.TryCreate(href, UriKind.Absolute, out uri)
            : Uri.TryCreate(baseUri, href, out uri);

        if (!parsed || (uri!.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        string host;
        try
        {
            // IdnHost is the punycode form, but it drops the brackets an IPv6 address needs.
            host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        }
        catch (UriFormatException)
        {
            // A host such as "ü_-.com" parses but has no punycode form, so it is an unusable link.
            return null;
        }

        // Built from parts so that user name, password and fragment are left out.
        // Uri already lowercases the scheme and turns an empty path into "/".
        var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
        var url = $"{uri.Scheme}://{host}{port}{uri.PathAndQuery}";
        return url.Length <= MaxUrlLength ? url : null;
    }
}
