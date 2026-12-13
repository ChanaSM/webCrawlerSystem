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
      <p className="muted">Job ID: {jobId}</p>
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
