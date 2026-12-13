using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class DomainLinkRatioTests
{
    [Fact]
    public void Divides_links_on_the_start_host_by_all_links()
    {
        var result = DomainLinkRatio.Calculate(
            ["https://a.com/1", "https://a.com/2", "https://b.com/"], "a.com");

        Assert.Equal(2, result.Internal);
        Assert.Equal(3, result.Total);
        Assert.Equal(0.6667, result.Ratio, 4);
    }

    [Fact]
    public void Is_zero_when_there_are_no_links() =>
        Assert.Equal(new LinkRatio(0, 0, 0), DomainLinkRatio.Calculate([], "a.com"));

    [Theory]
    [InlineData("https://www.a.com/")]
    [InlineData("https://sub.a.com/")]
    [InlineData("https://a.com.evil.com/")]
    [InlineData("https://b.com/?u=a.com")]
    public void Treats_any_other_host_as_external(string link) =>
        Assert.Equal(new LinkRatio(0, 1, 0), DomainLinkRatio.Calculate([link], "a.com"));

    [Theory]
    [InlineData("http://a.com/")]
    [InlineData("https://a.com:8080/")]
    public void Compares_the_host_only_not_scheme_or_port(string link) =>
        Assert.Equal(new LinkRatio(1, 1, 1), DomainLinkRatio.Calculate([link], "A.com"));

    [Fact]
    public void Counts_a_repeated_link_once() =>
        Assert.Equal(
            new LinkRatio(1, 2, 0.5),
            DomainLinkRatio.Calculate(["https://a.com/", "https://a.com/", "https://b.com/"], "a.com"));
}
