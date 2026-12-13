namespace Crawl.Domain;

public enum PageStatus
{
    Queued,
    Done,
    Failed,
}

/// <param name="Links">All distinct outgoing http(s) links, internal and external.</param>
/// <param name="ChildrenToEnqueue">Internal links within the depth limit; may include already known pages.</param>
public record PageResult(
    PageStatus Status,
    int? HttpStatus,
    string? Error,
    IReadOnlyList<string> Links,
    LinkRatio Ratio,
    IReadOnlyList<string> ChildrenToEnqueue);

public class PageProcessor(IPageFetcher fetcher)
{
    public async Task<PageResult> ProcessAsync(
        Uri url, int depth, int maxDepth, string startHost, CancellationToken cancellationToken = default)
    {
        var fetched = await fetcher.FetchAsync(url, cancellationToken);

        if (fetched.Error is not null)
        {
            return WithoutLinks(PageStatus.Failed, fetched.HttpStatus, fetched.Error);
        }

        if (fetched.Html is null)
        {
            // A job whose start page is not HTML has nothing to crawl; elsewhere it is just a leaf.
            var status = depth == 0 ? PageStatus.Failed : PageStatus.Done;
            return WithoutLinks(status, fetched.HttpStatus, "Not an HTML page");
        }

        var links = LinkExtractor.Extract(fetched.Html, fetched.FinalUrl);
        IReadOnlyList<string> children = depth < maxDepth
            ? links.Where(link => DomainLinkRatio.IsInternal(link, startHost)).ToList()
            : [];

        return new PageResult(
            PageStatus.Done,
            fetched.HttpStatus,
            null,
            links,
            DomainLinkRatio.Calculate(links, startHost),
            children);
    }

    private static PageResult WithoutLinks(PageStatus status, int? httpStatus, string error) =>
        new(status, httpStatus, error, [], new LinkRatio(0, 0, 0), []);
}
