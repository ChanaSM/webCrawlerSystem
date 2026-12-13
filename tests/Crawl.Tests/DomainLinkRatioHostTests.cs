using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class DomainLinkRatioHostTests
{
    [Theory]
    [InlineData("https://bücher.de/x", "xn--bcher-kva.de")]
    [InlineData("https://xn--bcher-kva.de/x", "bücher.de")]
    [InlineData("https://user:pw@a.com/x", "a.com")]
    [InlineData("http://[::1]/x", "[::1]")]
    public void Treats_every_spelling_of_the_start_host_as_internal(string link, string startHost) =>
        Assert.Equal(new LinkRatio(1, 1, 1), DomainLinkRatio.Calculate([link], startHost));

    [Fact]
    public void Counts_spellings_of_one_page_once_after_normalization()
    {
        string[] hrefs = ["https://bücher.de/x", "https://xn--bcher-kva.de/x", "https://user@bücher.de/x"];

        var links = hrefs.Select(href => UrlNormalizer.Normalize(href)!);

        Assert.Equal(new LinkRatio(1, 1, 1), DomainLinkRatio.Calculate(links, "bücher.de"));
    }
}
