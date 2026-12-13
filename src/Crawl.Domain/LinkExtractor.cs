using AngleSharp.Html.Parser;

namespace Crawl.Domain;

public static class LinkExtractor
{
    /// <summary>Distinct normalized http(s) targets of the page's anchors, in document order.</summary>
    public static IReadOnlyList<string> Extract(string html, Uri pageUrl)
    {
        using var document = new HtmlParser().ParseDocument(html);

        var baseHref = document.QuerySelector("base[href]")?.GetAttribute("href");
        var baseUri = Uri.TryCreate(pageUrl, baseHref, out var declared) ? declared : pageUrl;

        return document.QuerySelectorAll("a[href]")
            .Select(anchor => UrlNormalizer.Normalize(anchor.GetAttribute("href")!, baseUri))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
