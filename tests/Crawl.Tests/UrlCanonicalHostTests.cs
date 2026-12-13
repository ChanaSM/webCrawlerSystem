using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class UrlCanonicalHostTests
{
    [Theory]
    [InlineData("https://user:pw@a.com/x", "https://a.com/x")]
    [InlineData("https://user@a.com/x", "https://a.com/x")]
    [InlineData("http://user:pw@a.com:8080/x?q=1#f", "http://a.com:8080/x?q=1")]
    public void Drops_user_name_and_password(string url, string expected) =>
        Assert.Equal(expected, UrlNormalizer.Normalize(url));

    [Theory]
    [InlineData("https://bücher.de/x")]
    [InlineData("https://BÜCHER.de/x")]
    [InlineData("https://XN--BCHER-KVA.de/x")]
    public void Writes_international_hosts_as_punycode(string url) =>
        Assert.Equal("https://xn--bcher-kva.de/x", UrlNormalizer.Normalize(url));

    [Fact]
    public void Keeps_the_brackets_of_an_ipv6_host() =>
        Assert.Equal("http://[::1]:8080/a", UrlNormalizer.Normalize("http://[::1]:8080/a"));

    [Fact]
    public void Ignores_a_host_that_has_no_punycode_form() =>
        Assert.Null(UrlNormalizer.Normalize("https://ü_-.com/"));
}
