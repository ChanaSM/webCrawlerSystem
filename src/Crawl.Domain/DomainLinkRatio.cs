namespace Crawl.Domain;

public readonly record struct LinkRatio(int Internal, int Total, double Ratio);

public static class DomainLinkRatio
{
    /// <summary>True when the link's host is exactly the host of the job's initial URL.</summary>
    public static bool IsInternal(string normalizedLink, string startHost) =>
        string.Equals(
            new Uri(normalizedLink).IdnHost,
            new UriBuilder(Uri.UriSchemeHttp, startHost).Uri.IdnHost,
            StringComparison.OrdinalIgnoreCase);

    /// <param name="normalizedLinks">Output of <see cref="UrlNormalizer"/>; repeats are counted once.</param>
    public static LinkRatio Calculate(IEnumerable<string> normalizedLinks, string startHost)
    {
        var links = normalizedLinks.Distinct(StringComparer.Ordinal).ToList();
        var internalCount = links.Count(link => IsInternal(link, startHost));

        return new LinkRatio(internalCount, links.Count, links.Count == 0 ? 0 : (double)internalCount / links.Count);
    }
}
