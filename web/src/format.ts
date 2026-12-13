import type { JobStatus, JobSummary } from './api';

export function isTerminal(status: JobStatus): boolean {
  return status === 'Completed' || status === 'Failed' || status === 'Canceled';
}

/** Processed and discovered page counts. The total grows while the crawl discovers links. */
export function progress(job: Pick<JobSummary, 'pagesQueued' | 'pagesDone' | 'pagesFailed'>) {
  const processed = job.pagesDone + job.pagesFailed;
  return { processed, total: processed + job.pagesQueued };
}

export function formatTime(value: string | null): string {
  return value ? new Date(value).toLocaleString() : '-';
}

export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
