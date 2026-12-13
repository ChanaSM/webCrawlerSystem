using Crawl.Domain;
using Xunit;

namespace Crawl.Tests;

public class TreeBuilderTests
{
    private static TreePage Page(long id, int depth) => new(id, $"u{id}", depth, PageStatus.Done, 0.5, 2);

    private static string Shape(TreeNode node) =>
        node.Children.Count == 0 ? node.Url : $"{node.Url}({string.Join(",", node.Children.Select(Shape))})";

    [Fact]
    public void A_cycle_shows_each_page_once()
    {
        var tree = TreeBuilder.Build(
            [Page(1, 0), Page(2, 1)],
            [new(1, 2), new(2, 1), new(2, 2)]);

        Assert.Equal("u1(u2)", Shape(tree));
    }

    [Fact]
    public void A_shared_child_goes_under_its_first_parent()
    {
        var tree = TreeBuilder.Build(
            [Page(4, 2), Page(3, 1), Page(2, 1), Page(1, 0)],
            [new(3, 4), new(1, 3), new(2, 4), new(1, 2)]);

        Assert.Equal("u1(u2(u4),u3)", Shape(tree));
    }

    [Fact]
    public void A_page_is_placed_at_its_shortest_distance_from_the_root()
    {
        // Page 3 was first stored at depth 2, but the root also links to it.
        var tree = TreeBuilder.Build(
            [Page(1, 0), Page(2, 1), Page(3, 2)],
            [new(1, 2), new(2, 3), new(1, 3)]);

        Assert.Equal("u1(u2,u3)", Shape(tree));
        Assert.Equal(1, tree.Children[1].Depth);
    }

    [Fact]
    public void Nodes_carry_the_page_data()
    {
        var tree = TreeBuilder.Build([new(7, "u", 0, PageStatus.Failed, 0.25, 4)], []);

        Assert.Equal(("u", 0, PageStatus.Failed, 0.25, 4),
            (tree.Url, tree.Depth, tree.Status, tree.Ratio, tree.OutgoingLinkCount));
        Assert.Empty(tree.Children);
    }
}
