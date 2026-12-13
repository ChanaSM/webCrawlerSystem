namespace Crawl.Domain;

public record TreePage(long Id, string Url, int Depth, PageStatus Status, double Ratio, int OutgoingLinkCount);

public record TreeEdge(long ParentId, long ChildId);

public record TreeNode(
    string Url, int Depth, PageStatus Status, double Ratio, int OutgoingLinkCount, List<TreeNode> Children);

public static class TreeBuilder
{
    /// <summary>
    /// Turns the crawl graph into a tree, breadth first from the depth 0 page: every page appears once,
    /// at its shortest distance from the root, under the first parent that reaches it.
    /// </summary>
    public static TreeNode Build(IReadOnlyCollection<TreePage> pages, IEnumerable<TreeEdge> edges)
    {
        var pagesById = pages.ToDictionary(page => page.Id);
        // Page ids grow in discovery order, so sorting by them gives the same tree on every read.
        // An edge to a page that was not loaded is left out, so partial data still gives a tree.
        var childIds = edges
            .Where(edge => pagesById.ContainsKey(edge.ChildId))
            .OrderBy(edge => edge.ChildId)
            .ToLookup(edge => edge.ParentId, edge => edge.ChildId);

        var rootPage = pages.Single(page => page.Depth == 0);
        var root = ToNode(rootPage, 0);
        var placed = new HashSet<long> { rootPage.Id };
        var queue = new Queue<(long Id, TreeNode Node)>([(rootPage.Id, root)]);

        while (queue.TryDequeue(out var parent))
        {
            foreach (var childId in childIds[parent.Id].Where(placed.Add))
            {
                var child = ToNode(pagesById[childId], parent.Node.Depth + 1);
                parent.Node.Children.Add(child);
                queue.Enqueue((childId, child));
            }
        }

        return root;
    }

    private static TreeNode ToNode(TreePage page, int depth) =>
        new(page.Url, depth, page.Status, page.Ratio, page.OutgoingLinkCount, []);
}
