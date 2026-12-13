export type JobStatus = 'Pending' | 'Running' | 'Completed' | 'Failed' | 'Canceled';
export type PageStatus = 'Queued' | 'Done' | 'Failed';

export interface JobSummary {
  jobId: string;
  url: string;
  maxDepth: number;
  status: JobStatus;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  failureReason: string | null;
  pagesQueued: number;
  pagesDone: number;
  pagesFailed: number;
  maxPages: number;
}

export interface TreeNode {
  url: string;
  depth: number;
  status: PageStatus;
  ratio: number;
  outgoingLinkCount: number;
  children: TreeNode[];
}

export interface JobTree {
  root: TreeNode;
}

export interface HistoryItem {
  jobId: string;
  url: string;
  status: JobStatus;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
}

export interface HistoryPage {
  items: HistoryItem[];
  page: number;
  pageSize: number;
  total: number;
}

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

interface ProblemDetails {
  title?: string;
  detail?: string;
  errors?: Record<string, string[]>;
}

export function problemMessage(problem: ProblemDetails | null, status: number): string {
  const fieldErrors = Object.values(problem?.errors ?? {}).flat();
  if (fieldErrors.length > 0) return fieldErrors.join(' ');
  return problem?.detail ?? problem?.title ?? `Request failed (HTTP ${status}).`;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, init);
  if (!response.ok) {
    // A proxy error page is not JSON; the HTTP status is then all there is to report.
    const problem: ProblemDetails | null = await response.json().catch(() => null);
    throw new ApiError(problemMessage(problem, response.status), response.status);
  }
  return response.json() as Promise<T>;
}

export function createJob(url: string, maxDepth?: number): Promise<{ jobId: string }> {
  return request('/api/jobs', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ url, maxDepth }),
  });
}

export function getJob(jobId: string, signal?: AbortSignal): Promise<JobSummary> {
  return request(`/api/jobs/${encodeURIComponent(jobId)}`, { signal });
}

export function getTree(jobId: string, signal?: AbortSignal): Promise<JobTree> {
  return request(`/api/jobs/${encodeURIComponent(jobId)}/tree`, { signal });
}

export function getHistory(page: number, pageSize: number, signal?: AbortSignal): Promise<HistoryPage> {
  return request(`/api/jobs?page=${page}&pageSize=${pageSize}`, { signal });
}
