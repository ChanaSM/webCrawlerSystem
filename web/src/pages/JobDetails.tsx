import { useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import { ApiError, getJob, JobSummary } from '../api';
import { JobTreeSection } from '../components/JobTreeSection';
import { errorText, formatTime, isTerminal, progress } from '../format';

const POLL_MS = 1500;

export function JobDetails() {
  const { jobId = '' } = useParams();
  // Keyed so that moving to another job starts from a clean state.
  return <Job key={jobId} jobId={jobId} />;
}

function Job({ jobId }: { jobId: string }) {
  const [job, setJob] = useState<JobSummary | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    let timer: number | undefined;

    // The next poll is scheduled only after this one ends, so requests never overlap.
    async function poll() {
      try {
        const next = await getJob(jobId, controller.signal);
        setJob(next);
        setError(null);
        if (isTerminal(next.status)) return;
      } catch (e) {
        if (controller.signal.aborted) return;
        setError(errorText(e));
        if (e instanceof ApiError && e.status === 404) return;
      }
      timer = window.setTimeout(poll, POLL_MS);
    }

    void poll();
    return () => {
      controller.abort();
      window.clearTimeout(timer);
    };
  }, [jobId]);

  return (
    <>
      <h1>Job Details</h1>
      <JobIdLabel jobId={jobId} />
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      {!job && !error && <p className="state">Loading job...</p>}
      {job && <Summary job={job} />}
      {job?.status === 'Completed' && <JobTreeSection jobId={jobId} />}
    </>
  );
}

// Display only: the short form is a label, the API and routes keep the full GUID.
function JobIdLabel({ jobId }: { jobId: string }) {
  const [feedback, setFeedback] = useState('');

  useEffect(() => {
    if (!feedback) return;
    const timer = window.setTimeout(() => setFeedback(''), 2000);
    return () => window.clearTimeout(timer);
  }, [feedback]);

  async function copy() {
    try {
      await navigator.clipboard.writeText(jobId);
      setFeedback('Copied');
    } catch {
      // The clipboard can be blocked, or missing on plain http outside localhost.
      setFeedback('Copy failed, select the ID below');
    }
  }

  return (
    <div className="job-id">
      <strong title={jobId}>Job #{jobId.slice(0, 8)}</strong>
      <button type="button" onClick={copy}>
        Copy full ID
      </button>
      <span role="status">{feedback}</span>
      <small className="muted">{jobId}</small>
    </div>
  );
}

function Summary({ job }: { job: JobSummary }) {
  const { processed, total } = progress(job);
  return (
    <section className="card">
      <dl>
        <dt>URL</dt>
        <dd>{job.url}</dd>
        <dt>Status</dt>
        <dd>
          <span className={`badge ${job.status}`}>{job.status}</span>
        </dd>
        <dt>Max depth</dt>
        <dd>{job.maxDepth}</dd>
        <dt>Created</dt>
        <dd>{formatTime(job.createdAt)}</dd>
        <dt>Started</dt>
        <dd>{formatTime(job.startedAt)}</dd>
        <dt>Completed</dt>
        <dd>{formatTime(job.completedAt)}</dd>
        {job.failureReason && (
          <>
            <dt>Failure reason</dt>
            <dd className="error">{job.failureReason}</dd>
          </>
        )}
      </dl>
      <progress value={processed} max={Math.max(total, 1)} />
      <p>
        {processed} of {total} discovered pages processed ({job.pagesFailed} failed, limit {job.maxPages})
      </p>
    </section>
  );
}
