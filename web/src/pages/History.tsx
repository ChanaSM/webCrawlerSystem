import { useEffect, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { getHistory, HistoryPage } from '../api';
import { errorText, formatTime } from '../format';

const PAGE_SIZE = 20;

export function History() {
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const page = Math.max(1, Math.floor(Number(params.get('page'))) || 1);
  const [data, setData] = useState<HistoryPage | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError(null);
    getHistory(page, PAGE_SIZE, controller.signal)
      .then(setData)
      .catch((e) => {
        if (!controller.signal.aborted) setError(errorText(e));
      });
    return () => controller.abort();
  }, [page]);

  const lastPage = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return (
    <>
      <h1>History</h1>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!data && !error && <p className="state">Loading history...</p>}
      {data && data.total === 0 && (
        <p className="state">
          No jobs yet. <Link to="/">Start a crawl</Link>
        </p>
      )}
      {data && data.total > 0 && (
        <>
          <div className="card table-wrap">
            <table>
              <thead>
                <tr>
                  <th>URL</th>
                  <th>Status</th>
                  <th>Created</th>
                  <th>Started</th>
                  <th>Completed</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((job) => (
                  <tr key={job.jobId} onClick={() => navigate(`/jobs/${job.jobId}`)}>
                    <td>
                      {/* A real link keeps rows reachable by keyboard. */}
                      <Link to={`/jobs/${job.jobId}`} onClick={(e) => e.stopPropagation()}>
                        {job.url}
                      </Link>
                    </td>
                    <td>
                      <span className={`badge ${job.status}`}>{job.status}</span>
                    </td>
                    <td>{formatTime(job.createdAt)}</td>
                    <td>{formatTime(job.startedAt)}</td>
                    <td>{formatTime(job.completedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="pager">
            <button disabled={page <= 1} onClick={() => setParams({ page: String(page - 1) })}>
              Previous
            </button>
            <span>
              Page {page} of {lastPage} ({data.total} jobs)
            </span>
            <button disabled={page >= lastPage} onClick={() => setParams({ page: String(page + 1) })}>
              Next
            </button>
          </p>
        </>
      )}
    </>
  );
}
