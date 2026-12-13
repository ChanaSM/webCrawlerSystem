import type { TreeNode } from '../api';

export function PageTree({ node }: { node: TreeNode }) {
  const label = (
    <>
      <a href={node.url} target="_blank" rel="noreferrer">
        {node.url}
      </a>{' '}
      {node.status === 'Done' ? (
        <span className="pill">{`Domain Link Ratio ${node.ratio.toFixed(2)} (${node.outgoingLinkCount} links)`}</span>
      ) : (
        <span className={`badge ${node.status}`}>{node.status}</span>
      )}
    </>
  );

  if (node.children.length === 0) return <li className="leaf">{label}</li>;

  return (
    <li>
      <details open={node.depth === 0}>
        <summary>{label}</summary>
        <ul>
          {node.children.map((child) => (
            <PageTree key={child.url} node={child} />
          ))}
        </ul>
      </details>
    </li>
  );
}
