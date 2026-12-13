using System.Net;
using System.Text;
using System.Text.Json;
using Crawl.Domain;
using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;
using Crawl.Worker;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Crawl.Tests;

public class CrawlMessageHandlerTests : IWorkStore, IPageFetcher, ICrawlPublisher, IFailureQueue
{
    private static readonly Guid JobId = Guid.NewGuid();
    private readonly List<string> _calls = [];
    private readonly List<CrawlPageMessage> _published = [];
    private PageWork? _page = new(JobId, PageStatus.Queued, "https://site.test/", 1, "site.test", 2);
    private IReadOnlyList<PageRef> _children = [new PageRef(8, "https://site.test/a", 2)];
    private Exception? _fetchFailure;
    private Exception? _publishFailure;
    private Exception? _markFailure;

    [Fact]
    public async Task A_queued_page_is_saved_then_its_children_published_then_completion_checked()
    {
        await Handle(Message());

        Assert.Equal(["running", "fetch", "save depth 1", "publish 8", "complete"], _calls);
        var child = Assert.Single(_published);
        Assert.Equal((JobId, 8L, "https://site.test/a", 2, "corr"),
            (child.JobId, child.PageId, child.Url, child.Depth, child.CorrelationId));
    }

    [Theory]
    [InlineData(PageStatus.Done)]
    [InlineData(PageStatus.Failed)]
    public async Task A_finished_page_is_not_fetched_again_and_its_queued_children_are_republished(PageStatus status)
    {
        _page = _page! with { Status = status };

        await Handle(Message());

        Assert.Equal(["children", "publish 8", "complete"], _calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task A_failure_is_retried_with_the_next_attempt_number(int attempt)
    {
        _fetchFailure = new HttpRequestException("HTTP 503");

        await Handle(Message(), attempt);

        Assert.Equal(["running", "fetch", $"retry {attempt + 1}"], _calls);
    }

    [Fact]
    public async Task A_failed_publish_of_children_is_retried()
    {
        _publishFailure = new InvalidOperationException("broker down");

        await Handle(Message());

        Assert.Equal("retry 2", _calls[^1]);
    }

    [Fact]
    public async Task The_fourth_failure_fails_the_page_and_dead_letters()
    {
        _fetchFailure = new HttpRequestException("HTTP 503");

        await Handle(Message(), attempt: 4);

        Assert.Equal(["running", "fetch", "dlq HTTP 503", "failed HTTP 503", "complete"], _calls);
    }

    [Fact]
    public async Task If_the_page_cannot_be_marked_failed_the_message_is_not_given_up()
    {
        _fetchFailure = new HttpRequestException("HTTP 503");
        _markFailure = new InvalidOperationException("database down");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Handle(Message(), attempt: 4));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task An_unreadable_message_goes_straight_to_the_dlq(string body)
    {
        await Handle(Encoding.UTF8.GetBytes(body));

        Assert.StartsWith("dlq ", Assert.Single(_calls));
    }

    [Fact]
    public async Task A_message_for_an_unknown_page_goes_to_the_dlq()
    {
        _page = null;

        await Handle(Message());

        Assert.StartsWith("dlq ", Assert.Single(_calls));
    }

    [Fact]
    public async Task Shutdown_is_not_counted_as_a_failure()
    {
        using var stopping = new CancellationTokenSource();
        stopping.Cancel();
        _fetchFailure = new OperationCanceledException(stopping.Token);

        await Assert.ThrowsAsync<OperationCanceledException>(() => Handle(Message(), 1, stopping.Token));
        Assert.DoesNotContain(_calls, call => call.StartsWith("retry"));
    }

    private Task Handle(byte[] body, int attempt = 1, CancellationToken token = default) =>
        new CrawlMessageHandler(
            this, new PageProcessor(this), this, this, NullLogger<CrawlMessageHandler>.Instance)
            .HandleAsync(body, attempt, token);

    private static byte[] Message() => JsonSerializer.SerializeToUtf8Bytes(
        new CrawlPageMessage(Guid.NewGuid(), JobId, 7, "https://site.test/", 1, "corr"),
        MessageJson.Options);

    private Task Record(string call)
    {
        _calls.Add(call);
        return Task.CompletedTask;
    }

    Task<PageWork?> IWorkStore.GetPageAsync(long pageId, CancellationToken token) => Task.FromResult(_page);

    Task IWorkStore.MarkRunningAsync(Guid jobId, CancellationToken token) => Record("running");

    async Task<IReadOnlyList<PageRef>> IWorkStore.SavePageResultAsync(
        Guid jobId, long pageId, int processedDepth, PageResult result, CancellationToken token)
    {
        await Record($"save depth {processedDepth}");
        return _children;
    }

    async Task<IReadOnlyList<PageRef>> IWorkStore.GetQueuedChildrenAsync(
        Guid jobId, long pageId, CancellationToken token)
    {
        await Record("children");
        return _children;
    }

    Task IWorkStore.MarkPageFailedAsync(Guid jobId, long pageId, string error, CancellationToken token) =>
        _markFailure is null ? Record($"failed {error}") : Task.FromException(_markFailure);

    async Task<bool> IWorkStore.TryCompleteJobAsync(Guid jobId, CancellationToken token)
    {
        await Record("complete");
        return true;
    }

    async Task<FetchResult> IPageFetcher.FetchAsync(Uri url, CancellationToken token)
    {
        await Record("fetch");
        return _fetchFailure is null ? new FetchResult(url, 200, "<a href=/a>a</a>") : throw _fetchFailure;
    }

    async Task ICrawlPublisher.PublishAsync(CrawlPageMessage message, CancellationToken token)
    {
        await Record($"publish {message.PageId}");
        if (_publishFailure is not null)
        {
            throw _publishFailure;
        }

        _published.Add(message);
    }

    Task IFailureQueue.RetryAsync(ReadOnlyMemory<byte> body, int attempt, CancellationToken token) =>
        Record($"retry {attempt}");

    Task IFailureQueue.DeadLetterAsync(
        ReadOnlyMemory<byte> body, int attempt, string reason, CancellationToken token) => Record($"dlq {reason}");
}

public class HttpPageFetcherTests
{
    private static readonly Uri Url = new("https://site.test/");
    private int _calls;

    [Fact]
    public async Task Html_is_returned()
    {
        var result = await Fetch(_ => Respond(HttpStatusCode.OK, "<a href=x>x</a>"));

        Assert.Equal((200, "<a href=x>x</a>", null), (result.HttpStatus, result.Html, result.Error));
        Assert.Equal(Url, result.FinalUrl);
    }

    [Fact]
    public async Task Other_content_types_have_no_html()
    {
        var result = await Fetch(_ => Respond(HttpStatusCode.OK, "{}", "application/json"));

        Assert.Equal((200, null, null), (result.HttpStatus, result.Html, result.Error));
    }

    [Fact]
    public async Task A_404_is_permanent_and_asked_once()
    {
        var result = await Fetch(_ => Respond(HttpStatusCode.NotFound, "no"));

        Assert.Equal((404, "HTTP 404"), (result.HttpStatus, result.Error));
        Assert.Equal(1, _calls);
    }

    [Fact]
    public async Task A_transient_status_is_tried_again()
    {
        var result = await Fetch(call => call < 3
            ? Respond(HttpStatusCode.ServiceUnavailable, "")
            : Respond(HttpStatusCode.OK, "ok"));

        Assert.Equal("ok", result.Html);
        Assert.Equal(3, _calls);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(429)]
    public async Task A_lasting_transient_status_is_thrown_after_three_tries(int status)
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => Fetch(_ => Respond((HttpStatusCode)status, "")));

        Assert.Equal(3, _calls);
    }

    [Fact]
    public async Task A_timeout_is_thrown_after_three_tries()
    {
        var handler = new Handler(async token =>
        {
            _calls++;
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("unreachable");
        });

        await Assert.ThrowsAsync<TimeoutException>(
            () => Fetcher(handler).FetchAsync(Url, CancellationToken.None));
        Assert.Equal(3, _calls);
    }

    [Fact]
    public async Task The_body_is_cut_at_2_megabytes()
    {
        var result = await Fetch(_ => Respond(HttpStatusCode.OK, new string('a', HttpPageFetcher.MaxBodyBytes + 10)));

        Assert.Equal(HttpPageFetcher.MaxBodyBytes, result.Html!.Length);
    }

    private Task<Crawl.Domain.FetchResult> Fetch(Func<int, HttpResponseMessage> respond) =>
        Fetcher(new Handler(_ => Task.FromResult(respond(++_calls)))).FetchAsync(Url, CancellationToken.None);

    private static HttpPageFetcher Fetcher(Handler handler) =>
        new(new HttpClient(handler), NullLogger<HttpPageFetcher>.Instance)
        {
            TryTimeout = TimeSpan.FromMilliseconds(50),
            FirstBackoff = TimeSpan.FromMilliseconds(1),
        };

    private static HttpResponseMessage Respond(HttpStatusCode status, string body, string type = "text/html") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => respond(cancellationToken);
    }
}

public class RetryPolicyTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void A_message_is_retried_three_times(int attempt, bool retry) =>
        Assert.Equal(retry, RetryPolicy.ShouldRetryMessage(attempt));

    [Theory]
    [InlineData(408, true)]
    [InlineData(429, true)]
    [InlineData(500, true)]
    [InlineData(503, true)]
    [InlineData(301, false)]
    [InlineData(403, false)]
    [InlineData(404, false)]
    public void Only_timeout_throttling_and_server_errors_are_transient(int status, bool transient) =>
        Assert.Equal(transient, RetryPolicy.IsTransient((HttpStatusCode)status));
}

public class BrokerDownTests
{
    [Fact]
    public async Task Worker_starts_without_broker_and_database_and_reports_unhealthy()
    {
        await using var factory = new WebApplicationFactory<CrawlWorker>().WithWebHostBuilder(host => host
            .UseSetting("ConnectionStrings:Crawl", "Host=localhost;Port=1;Timeout=1;Username=x;Password=x")
            .UseSetting("ConnectionStrings:RabbitMq", "amqp://localhost:1"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
