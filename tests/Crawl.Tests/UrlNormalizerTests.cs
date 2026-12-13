using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class UrlNormalizerTests
{
    [Theory]
    [InlineData("https://a.com/x/", "../y#top", "https://a.com/y")]
    [InlineData("https://a.com/x/p", "q", "https://a.com/x/q")]
    [InlineData("https://a.com/x/p", "/q", "https://a.com/q")]
    [InlineData("https://a.com/x/p", "?page=2", "https://a.com/x/p?page=2")]
    [InlineData("https://a.com/x/p", "//b.com/z", "https://b.com/z")]
    [InlineData("https://a.com/p", "#sec", "https://a.com/p")]
    [InlineData("https://a.com/p", "", "https://a.com/p")]
    [InlineData("https://a.com/p", "  /q  ", "https://a.com/q")]
    public void Resolves_relative_links_and_drops_fragments(string page, string href, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(href, new Uri(page)));

    [Theory]
    [InlineData("HTTPS://A.COM:443", "https://a.com/")]
    [InlineData("http://a.com:80/x", "http://a.com/x")]
    [InlineData("http://a.com:8080/q?b=1", "http://a.com:8080/q?b=1")]
    [InlineData("https://a.com/Path/?Q=A&b=%20#f", "https://a.com/Path/?Q=A&b=%20")]
    [InlineData("https://a.com/dir", "https://a.com/dir")]
    [InlineData("https://a.com/dir/", "https://a.com/dir/")]
    public void Canonicalizes_absolute_urls(string url, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(url));

    [Theory]
    [InlineData("mailto:x@a.com")]
    [InlineData("tel:1")]
    [InlineData("javascript:void(0)")]
    [InlineData("data:text/plain,hi")]
    [InlineData("ftp://a.com")]
    [InlineData("http://")]
    public void Ignores_non_http_and_unparsable_links(string href) =>
        Assert.Null(UrlNormalizer.Normalize(href, new Uri("https://a.com/")));

    [Theory]
    [InlineData("/relative/only")]
    [InlineData("a.com")]
    public void Without_a_base_only_absolute_http_urls_are_accepted(string url) =>
        Assert.Null(UrlNormalizer.Normalize(url));

    [Fact]
    public void Skips_urls_longer_than_2048_characters()
    {
        var longest = "https://a.com/" + new string('x', 2048 - "https://a.com/".Length);

        Assert.Equal(longest, UrlNormalizer.Normalize(longest));
        Assert.Null(UrlNormalizer.Normalize(longest + "x"));
    }
}
