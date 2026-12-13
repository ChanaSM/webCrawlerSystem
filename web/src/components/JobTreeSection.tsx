import { useEffect, useState } from 'react';
import { getTree, TreeNode } from '../api';
import { errorText } from '../format';
import { PageTree } from './PageTree';

export function JobTreeSection({ jobId }: { jobId: string }) {
  const [root, setRoot] = useState<TreeNode | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setError(null);
    getTree(jobId, controller.signal)
      .then((tree) => setRoot(tree.root))
      .catch((e) => {
        if (!controller.signal.aborted) setError(errorText(e));
      });
    return () => controller.abort();
  }, [jobId, attempt]);

  return (
    <section className="card">
      <h2>Pages</h2>
      {error && (
        <p className="error" role="alert">
          {error} <button onClick={() => setAttempt(attempt + 1)}>Retry</button>
        </p>
      )}
      {!root && !error && <p className="state">Loading tree...</p>}
      {root && (
        <ul className="tree">
          <PageTree node={root} />
        </ul>
      )}
    </section>
  );
}
