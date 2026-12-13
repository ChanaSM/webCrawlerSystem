using System.Net;
using Crawl.Api;
using Crawl.Worker;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Xunit;

namespace Crawl.Tests;

public class HostSmokeTests
{
    [Fact]
    public async Task Api_and_worker_expose_health_and_log_json()
    {
        await AssertHealthyWithJsonLogs<ApiAssemblyMarker>();
        await AssertHealthyWithJsonLogs<CrawlWorker>();
    }

    private static async Task AssertHealthyWithJsonLogs<TMarker>() where TMarker : class
    {
        await using var factory = new WebApplicationFactory<TMarker>();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var console = factory.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value;
        Assert.Equal(ConsoleFormatterNames.Json, console.FormatterName);
    }
}
