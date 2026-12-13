using System.Net;
using System.Text;
using Crawl.Domain;

namespace Crawl.Worker;

public class HttpPageFetcher(HttpClient client, ILogger<HttpPageFetcher> logger) : IPageFetcher
{
    public const int MaxBodyBytes = 2 * 1024 * 1024;

    public TimeSpan TryTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan FirstBackoff { get; init; } = TimeSpan.FromMilliseconds(200);

    public async Task<FetchResult> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await FetchOnceAsync(url, cancellationToken);
            }
            catch (Exception exception) when (attempt < RetryPolicy.HttpTries
                && RetryPolicy.IsTransient(exception) && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Try {try} for {url} failed: {error}", attempt, url, exception.Message);
                await Task.Delay(FirstBackoff * (1 << (attempt - 1)), cancellationToken);
            }
        }
    }

    private async Task<FetchResult> FetchOnceAsync(Uri url, CancellationToken cancellationToken)
    {
        // Covers the headers and the body.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TryTimeout);
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var finalUrl = response.RequestMessage?.RequestUri ?? url;
            var status = (int)response.StatusCode;

            if (RetryPolicy.IsTransient(response.StatusCode))
            {
                throw new HttpRequestException($"HTTP {status}", null, response.StatusCode);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new FetchResult(finalUrl, status, null, $"HTTP {status}");
            }

            var isHtml = string.Equals(
                response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);
            return new FetchResult(
                finalUrl, status, isHtml ? await ReadCappedAsync(response.Content, timeout.Token) : null);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No complete answer within {TryTimeout.TotalSeconds} seconds", exception);
        }
    }

    private static async Task<string> ReadCappedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var body = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while (body.Length < MaxBodyBytes && (read = await stream.ReadAsync(
            chunk.AsMemory(0, (int)Math.Min(chunk.Length, MaxBodyBytes - body.Length)), cancellationToken)) > 0)
        {
            body.Write(chunk, 0, read);
        }

        body.Position = 0;
        using var reader = new StreamReader(body, EncodingFor(content.Headers.ContentType?.CharSet));
        return reader.ReadToEnd();
    }

    private static Encoding EncodingFor(string? charset)
    {
        if (string.IsNullOrEmpty(charset))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim('"'));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8; // the site named a character set that does not exist here
        }
    }
}

/// <summary>What is tried again, and how often.</summary>
public static class RetryPolicy
{
    public const int HttpTries = 3;
    public const int MessageRetries = 3;

    /// <param name="attempt">Number of the delivery that failed, starting at 1.</param>
    public static bool ShouldRetryMessage(int attempt) => attempt <= MessageRetries;

    public static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    /// <summary>A request that got no usable answer: network error, transient status or timeout.</summary>
    public static bool IsTransient(Exception exception) =>
        exception is HttpRequestException or IOException or TimeoutException;
}
