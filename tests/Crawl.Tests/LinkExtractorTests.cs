using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class LinkExtractorTests
{
    private static readonly Uri Page = new("https://a.com/dir/page");

    [Fact]
    public void Returns_distinct_normalized_http_links_in_document_order()
    {
        const string html = """
            <html><body>
              <a href="one">1</a>
              <a href="/two#x">2</a>
              <a href="one#again">1 again</a>
              <a href="HTTPS://B.COM">b</a>
              <a href="mailto:x@a.com">mail</a>
              <a href="tel:1">tel</a>
              <a name="no-href">none</a>
              <link href="/style.css" rel="stylesheet">
            </body></html>
            """;

        Assert.Equal(
            ["https://a.com/dir/one", "https://a.com/two", "https://b.com/"],
            LinkExtractor.Extract(html, Page));
    }

    [Theory]
    [InlineData("https://c.com/root/", "https://c.com/root/x")]
    [InlineData("/other/", "https://a.com/other/x")]
    [InlineData("http://", "https://a.com/dir/x")]
    public void Resolves_against_base_href(string baseHref, string expected)
    {
        var html = $"""<head><base href="{baseHref}"></head><body><a href="x">x</a></body>""";

        Assert.Equal([expected], LinkExtractor.Extract(html, Page));
    }

    [Fact]
    public void Returns_nothing_for_a_page_without_links() =>
        Assert.Empty(LinkExtractor.Extract("<p>no links <b>here", Page));
}
