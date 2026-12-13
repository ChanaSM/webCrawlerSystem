using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Crawl.Api;
using Crawl.Domain;
using Crawl.Infrastructure.Db;
using Crawl.Infrastructure.Messaging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Crawl.Tests;

public sealed class JobApiTests : IAsyncDisposable
{
    private readonly FakeJobStore _store = new();
    private readonly FakePublisher _publisher = new();
    private readonly WebApplicationFactory<ApiAssemblyMarker> _factory;
    private readonly HttpClient _client;

    public JobApiTests()
    {
        _factory = new WebApplicationFactory<ApiAssemblyMarker>().WithWebHostBuilder(host =>
            host.ConfigureTestServices(services =>
            {
                services.AddSingleton<IJobStore>(_store);
                services.AddSingleton<ICrawlPublisher>(_publisher);
                services.AddSingleton<IStartupFilter, StreamResponseBody>();
            }));
        _client = _factory.CreateClient();
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task Create_returns_the_job_id_and_publishes_the_root_with_default_depth_2()
    {
        var response = await _client.PostAsJsonAsync("/api/jobs", new { url = "HTTPS://Site.Test:443#top" });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var jobId = (await Json(response)).GetProperty("jobId").GetGuid();
        Assert.Equal(_store.JobId, jobId);
        Assert.Equal($"/api/jobs/{jobId}", response.Headers.Location!.OriginalString);
        Assert.Equal(("https://site.test/", "site.test", 2, 200), _store.Created);
        var message = Assert.Single(_publisher.Messages);
        Assert.Equal((jobId, 7L, "https://site.test/", 0), (message.JobId, message.PageId, message.Url, message.Depth));
        Assert.NotEmpty(message.CorrelationId);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"url":""}""")]
    [InlineData("""{"url":"ftp://x"}""")]
    [InlineData("""{"url":"/relative"}""")]
    [InlineData("""{"url":"https://site.test","maxDepth":9}""")]
    [InlineData("""{"url":"https://site.test","maxDepth":-1}""")]
    [InlineData("""not json""")]
    public async Task Create_rejects_bad_input_with_problem_details(string body)
    {
        var response = await _client.PostAsync("/api/jobs", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(_store.Created);
        Assert.Empty(_publisher.Messages);
    }

    [Fact]
    public async Task Publish_failure_fails_the_job_and_returns_503()
    {
        _publisher.Failure = new InvalidOperationException("broker down");

        var response = await _client.PostAsJsonAsync("/api/jobs", new { url = "https://site.test", maxDepth = 0 });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal((_store.JobId, "Message broker unavailable"), _store.Failed);
    }

    [Fact]
    public async Task Job_returns_status_as_text_and_page_counts()
    {
        _store.Job = new JobSummary(Job(JobStatus.Running), 3, 2, 1);

        var json = await Json(await _client.GetAsync($"/api/jobs/{_store.JobId}"));

        Assert.Equal("Running", json.GetProperty("status").GetString());
        Assert.Equal(_store.JobId, json.GetProperty("jobId").GetGuid());
        Assert.Equal(3, json.GetProperty("pagesQueued").GetInt32());
        Assert.Equal(2, json.GetProperty("pagesDone").GetInt32());
        Assert.Equal(1, json.GetProperty("pagesFailed").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("completedAt").ValueKind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/tree")]
    public async Task Unknown_job_is_404(string suffix)
    {
        var response = await _client.GetAsync($"/api/jobs/{Guid.NewGuid()}{suffix}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Tree_is_nested_and_ignores_an_edge_to_a_page_that_was_not_loaded()
    {
        _store.Tree = new TreeData(
            [
                new TreePage(1, "https://site.test/", 0, PageStatus.Done, 0.5, 2),
                new TreePage(2, "https://site.test/a", 1, PageStatus.Queued, 0, 0),
            ],
            [new TreeEdge(1, 2), new TreeEdge(1, 99)]);

        var root = (await Json(await _client.GetAsync($"/api/jobs/{_store.JobId}/tree"))).GetProperty("root");

        Assert.Equal(0.5, root.GetProperty("ratio").GetDouble());
        Assert.Equal(2, root.GetProperty("outgoingLinkCount").GetInt32());
        var child = Assert.Single(root.GetProperty("children").EnumerateArray().ToList());
        Assert.Equal("Queued", child.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("", 1, 20)]
    [InlineData("?page=3&pageSize=500", 3, 100)]
    public async Task History_pages_with_a_default_and_a_cap(string query, int page, int pageSize)
    {
        _store.History = new HistoryPage([Job(JobStatus.Completed)], 41);

        var json = await Json(await _client.GetAsync($"/api/jobs{query}"));

        Assert.Equal((page, pageSize), _store.HistoryRequest);
        Assert.Equal(page, json.GetProperty("page").GetInt32());
        Assert.Equal(pageSize, json.GetProperty("pageSize").GetInt32());
        Assert.Equal(41, json.GetProperty("total").GetInt32());
        Assert.Equal("Completed", Assert.Single(json.GetProperty("items").EnumerateArray().ToList())
            .GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?page=2147483647")]
    public async Task History_rejects_impossible_paging(string query)
    {
        var response = await _client.GetAsync($"/api/jobs{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(_store.HistoryRequest);
    }

    [Fact]
    public async Task Vite_dev_server_passes_cors_preflight()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/jobs");
        request.Headers.Add("Origin", "http://localhost:5173");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");

        var response = await _client.SendAsync(request);

        Assert.Equal("http://localhost:5173", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private JobEntity Job(JobStatus status) => new()
    {
        Id = _store.JobId,
        Url = "https://site.test/",
        StartHost = "site.test",
        MaxDepth = 2,
        MaxPages = 200,
        Status = status,
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    /// <summary>
    /// The .NET 8 test server cannot serialize JSON on a newer runtime (DOTNET_ROLL_FORWARD=Major): its
    /// response PipeWriter lacks UnflushedBytes. This writes through the response stream instead.
    /// </summary>
    private sealed class StreamResponseBody : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, request) =>
            {
                var original = context.Features.GetRequiredFeature<IHttpResponseBodyFeature>();
                var body = new StreamResponseBodyFeature(original.Stream, original);
                context.Features.Set<IHttpResponseBodyFeature>(body);
                await request(context);
                await body.CompleteAsync();
            });
            next(app);
        };
    }

    private sealed class FakePublisher : ICrawlPublisher
    {
        public List<CrawlPageMessage> Messages { get; } = [];
        public Exception? Failure { get; set; }

        public Task PublishAsync(CrawlPageMessage message, CancellationToken cancellationToken = default)
        {
            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeJobStore : IJobStore
    {
        public Guid JobId { get; } = Guid.NewGuid();
        public (string, string, int, int)? Created { get; private set; }
        public (Guid, string)? Failed { get; private set; }
        public (int, int)? HistoryRequest { get; private set; }
        public JobSummary? Job { get; set; }
        public TreeData? Tree { get; set; }
        public HistoryPage History { get; set; } = new([], 0);

        public Task<(Guid JobId, long RootPageId)> CreateJobWithRootAsync(
            string url, string startHost, int maxDepth, int maxPages, CancellationToken cancellationToken = default)
        {
            Created = (url, startHost, maxDepth, maxPages);
            return Task.FromResult((JobId, 7L));
        }

        public Task FailJobAsync(Guid jobId, string reason, CancellationToken cancellationToken = default)
        {
            Failed = (jobId, reason);
            return Task.CompletedTask;
        }

        public Task<JobSummary?> GetJobAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(jobId == JobId ? Job : null);

        public Task<TreeData?> GetTreeDataAsync(Guid jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult(jobId == JobId ? Tree : null);

        public Task<HistoryPage> GetHistoryAsync(
            int page, int pageSize, CancellationToken cancellationToken = default)
        {
            HistoryRequest = (page, pageSize);
            return Task.FromResult(History);
        }
    }
}
