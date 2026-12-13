using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class PageProcessorFixtureTests
{
    private const string Root = "https://site.test/";

    /// <summary>Serves the files in tests/fixtures as the site https://site.test/.</summary>
    private sealed class FixtureFetcher : IPageFetcher
    {
        public List<string> Requests { get; } = [];

        public Task<FetchResult> FetchAsync(Uri url, CancellationToken cancellationToken)
        {
            Requests.Add(url.AbsoluteUri);

            var name = url.AbsolutePath == "/" ? "index.html" : url.AbsolutePath.TrimStart('/');
            var path = Path.Combine(AppContext.BaseDirectory, "fixtures", name);

            return Task.FromResult(name.EndsWith(".pdf", StringComparison.Ordinal)
                ? new FetchResult(url, 200, null)
                : File.Exists(path)
                    ? new FetchResult(url, 200, File.ReadAllText(path))
                    : new FetchResult(url, 404, null, "HTTP 404"));
        }
    }

    private sealed class StubFetcher(FetchResult result) : IPageFetcher
    {
        public Task<FetchResult> FetchAsync(Uri url, CancellationToken cancellationToken) => Task.FromResult(result);
    }

    [Fact]
    public async Task Crawls_the_fixture_site_to_depth_2_without_repeating_a_page()
    {
        var fetcher = new FixtureFetcher();
        var processor = new PageProcessor(fetcher);

        // In-memory stand-in for the queue and the unique (job, url) key.
        var ids = new Dictionary<string, long> { [Root] = 1 };
        var queue = new Queue<(string Url, int Depth)>([(Root, 0)]);
        var pages = new List<TreePage>();
        var edges = new List<TreeEdge>();

        while (queue.TryDequeue(out var next))
        {
            var result = await processor.ProcessAsync(new Uri(next.Url), next.Depth, 2, "site.test");
            pages.Add(new(ids[next.Url], next.Url, next.Depth, result.Status, result.Ratio.Ratio, result.Ratio.Total));

            foreach (var child in result.ChildrenToEnqueue)
            {
                if (ids.TryAdd(child, ids.Count + 1))
                {
                    queue.Enqueue((child, next.Depth + 1));
                }

                edges.Add(new(ids[next.Url], ids[child]));
            }
        }

        Assert.Equal(
            [
                (Root, 0, 2, 1d),
                (Root + "a.html", 1, 3, 1d),
                (Root + "b.html", 1, 3, 2d / 3),
                (Root + "index.html", 2, 2, 1d),
                (Root + "c.html", 2, 1, 1d),
                (Root + "file.pdf", 2, 0, 0d),
            ],
            pages.Select(p => (p.Url, p.Depth, p.OutgoingLinkCount, p.Ratio)));
        Assert.All(pages, page => Assert.Equal(PageStatus.Done, page.Status));
        Assert.Equal(pages.Select(p => p.Url), fetcher.Requests);

        var tree = TreeBuilder.Build(pages, edges);
        Assert.Equal([Root + "a.html", Root + "b.html"], tree.Children.Select(n => n.Url));
        Assert.Equal([Root + "index.html"], tree.Children[0].Children.Select(n => n.Url));
        Assert.Equal([Root + "c.html", Root + "file.pdf"], tree.Children[1].Children.Select(n => n.Url));
    }

    [Fact]
    public async Task A_page_at_the_depth_limit_keeps_its_links_but_enqueues_nothing()
    {
        var result = await new PageProcessor(new FixtureFetcher())
            .ProcessAsync(new Uri(Root), 2, 2, "site.test");

        Assert.Equal(2, result.Links.Count);
        Assert.Empty(result.ChildrenToEnqueue);
    }

    [Theory]
    [InlineData(0, PageStatus.Failed)]
    [InlineData(1, PageStatus.Done)]
    public async Task Non_html_content_has_no_links_and_fails_only_the_root(int depth, PageStatus expected)
    {
        var fetcher = new StubFetcher(new FetchResult(new Uri(Root), 200, null));

        var result = await new PageProcessor(fetcher).ProcessAsync(new Uri(Root), depth, 2, "site.test");

        Assert.Equal((expected, 200, "Not an HTML page"), (result.Status, result.HttpStatus, result.Error));
        Assert.Empty(result.Links);
        Assert.Equal(new LinkRatio(0, 0, 0), result.Ratio);
        Assert.Empty(result.ChildrenToEnqueue);
    }

    [Fact]
    public async Task A_permanent_http_error_fails_the_page()
    {
        var result = await new PageProcessor(new FixtureFetcher())
            .ProcessAsync(new Uri(Root + "missing.html"), 1, 2, "site.test");

        Assert.Equal((PageStatus.Failed, 404, "HTTP 404"), (result.Status, result.HttpStatus, result.Error));
        Assert.Empty(result.Links);
        Assert.Empty(result.ChildrenToEnqueue);
    }

    [Fact]
    public async Task Relative_links_resolve_against_the_address_after_redirects()
    {
        var fetcher = new StubFetcher(new FetchResult(new Uri(Root + "docs/"), 200, "<a href=\"x\">x</a>"));

        var result = await new PageProcessor(fetcher).ProcessAsync(new Uri(Root + "docs"), 0, 2, "site.test");

        Assert.Equal([Root + "docs/x"], result.ChildrenToEnqueue);
    }
}
