namespace Crawl.Domain;

public interface IPageFetcher
{
    /// <summary>
    /// Returns the final outcome of a request. Transient failures (timeout, network, 5xx, 429)
    /// are thrown, so that the caller can retry the page later.
    /// </summary>
    Task<FetchResult> FetchAsync(Uri url, CancellationToken cancellationToken);
}

/// <param name="FinalUrl">Address that answered, after redirects.</param>
/// <param name="Html">Body of a successful HTML response; null otherwise.</param>
/// <param name="Error">Why the request failed for good (for example "HTTP 404"); null on success.</param>
public record FetchResult(Uri FinalUrl, int? HttpStatus, string? Html, string? Error = null);
