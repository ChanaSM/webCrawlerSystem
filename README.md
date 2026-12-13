# Web Crawler System

A job-based web crawler. You submit a URL, a worker crawls it in the background, and the UI shows progress,
a tree of the discovered pages, the Domain Link Ratio of each page, and a history of jobs.

**Verification status:** 126 tests pass, including the database tests against PostgreSQL 16. `docker compose up`
was run: a crawl of a local test site completed with the expected tree and ratios, without duplicate rows, and an
unreachable page went through the retries to the dead-letter queue.

Behind a proxy that inspects HTTPS, the containers do not trust the proxy's certificate, so HTTPS sites fail
with an SSL error until that certificate is added to the worker.

## Run locally

Requirement: Docker Desktop.

```bash
docker compose up --build
```

| What | Address |
|---|---|
| UI | http://localhost:3000 |
| API | http://localhost:8080/api/jobs |
| RabbitMQ management (user and password `crawl`) | http://localhost:15672 |

Tests (.NET 8 SDK). With only a newer SDK installed, prefix the command with `DOTNET_ROLL_FORWARD=Major`.

```bash
dotnet test
```

The database tests are skipped unless `CRAWL_TEST_DB` holds a PostgreSQL connection string.

CI (`.github/workflows/ci.yml`) runs all tests, with PostgreSQL, and builds the images on every push and pull
request.

## Architecture
<img width="404" height="668" alt="image" src="https://github.com/user-attachments/assets/c7cbde4e-76cf-47e0-9b03-f764ecee7266" />

```
React UI --> Crawl API --> PostgreSQL <-- Crawl Worker --> website
                 |                           ^  |
                 +---------> RabbitMQ -------+  | new links, one message per page
                                ^---------------+
```

| Project | Responsibility |
|---|---|
| `src/Crawl.Domain` | URL normalization, link extraction, ratio, page processing, tree building. No I/O |
| `src/Crawl.Infrastructure` | PostgreSQL schema and access, RabbitMQ connection and queues |
| `src/Crawl.Api` | Create job, job status, tree, history, health |
| `src/Crawl.Worker` | Consumes messages, downloads pages, retries, dead-letter, health |
| `web` | React screens: Start Crawl, Job Details, History |

### API

| Method | Path | Result |
|---|---|---|
| POST | `/api/jobs` with `{ "url": "...", "maxDepth": 2 }` | `202 { "jobId" }` |
| GET | `/api/jobs/{jobId}` | status, timestamps, failure reason, page counts |
| GET | `/api/jobs/{jobId}/tree` | hierarchical result (partial while running) |
| GET | `/api/jobs?page=1&pageSize=20` | history, newest first |
| GET | `/health` | on the API and on the worker |

### Key choices

| Choice | Why | Rejected |
|---|---|---|
| RabbitMQ | retry and dead-letter queues are simple to build | Kafka: no per-message retry or DLQ without extra topics |
| One message per page | a crash or a bad page costs one page, not one job | one message per job: everything restarts |
| PostgreSQL | native on arm64; `ON CONFLICT` and row locks | SQL Server: emulation only on Apple Silicon |
| Completion derived from data | a job is done when no page is `Queued` | a pending counter: a redelivery counts twice |
| Page limit under a row lock | count-then-insert is a race between workers | counting without a lock |
| Polling every 1.5 s | allowed by the task and simple | SSE / SignalR (stretch goal) |

### Data model

- `jobs`: status, timestamps, limits, `page_count`, failure reason.
- `pages`: one row per normalized URL per job (`UNIQUE (job_id, url)`), depth, status, links, ratio.
- `edges`: parent to child, primary key `(job_id, parent_page_id, child_page_id)`.
- Indexes: `pages (job_id, status)` for progress and completion, `edges (job_id, child_page_id)`,
  `jobs (created_at DESC, id DESC)` for history.

## Messaging

Queues: `crawl.pages` (work), `crawl.pages.retry` (5 s delay, then back to work), `crawl.pages.dlq`.

### Message schema

```json
{ "messageId": "guid", "jobId": "guid", "pageId": 1, "url": "https://example.com/",
  "depth": 0, "correlationId": "string" }
```

Headers: `x-attempt` (delivery number, from 1) and, in the dead-letter queue, `x-error`.

### Idempotency

Delivery is at-least-once. The database is the de-duplication authority:

- unique keys on pages and edges, inserts with `ON CONFLICT DO NOTHING`;
- a page that is no longer `Queued` is not processed again, only its still-queued children are republished;
- order of work: commit to the database, publish the children, acknowledge.

A crash at any point leads to a redelivery that is safe to repeat.

### Retry policy

| Level | What | Policy |
|---|---|---|
| HTTP | network error, no answer within 10 s, 408, 429, 5xx | 3 tries with a short backoff |
| Message | HTTP still failing, database or broker error | up to 3 redeliveries, 5 s apart |

Not transient: other 4xx, more than 5 redirects, a response that is not `text/html`.

### Dead-letter queue

A message goes there after the 4th failed delivery, or at once if the body is unreadable, ids are missing or
the page is unknown. The page is then marked `Failed`, so the job can still finish.

## Build steps

The system was built in these steps.

| Step | What it is | Main files | What it does |
|---|---|---|---|
| 1. Skeleton | the empty projects | `Crawler.sln`, `Directory.Build.props`, both `Program.cs`, `HostSmokeTests.cs` | two programs (API and Worker) that answer `/health` and log JSON |
| 2. Crawl rules | pure logic | `UrlNormalizer.cs`, `LinkExtractor.cs`, `DomainLinkRatio.cs` | one form for each URL, find the links in a page, compute the ratio |
| 3. Page processing | pure logic | `PageProcessor.cs`, `TreeBuilder.cs`, `JobStatus.cs`, `tests/fixtures` | decide what to crawl next (depth limit) and build the tree without loops |
| 4. Database | storage | `Crawl.Infrastructure/Db` | tables for jobs, pages and edges, no duplicates, the 200 page limit, job completion |
| 5. API | HTTP endpoints | `JobEndpoints.cs`, `JobContracts.cs` | create a job, read its status, tree and history |
| 6. Worker and queue | background processing | `RabbitMq.cs`, `CrawlMessageHandler.cs`, `HttpPageFetcher.cs` | take a page from the queue, download it, save it, retry or dead-letter |
| 7. Docker Compose | local setup | `docker-compose.yml`, `Dockerfile`, `.dockerignore` | run the database, queue, API, worker and UI with one command |
| 8. UI | React screens | `web/` | Start Crawl, Job Details with progress and tree, History |
| 9. CI | automatic checks | `.github/workflows/ci.yml`, `web/package-lock.json` | test and build on every push |
| 10. Documentation | this file | `README.md` | how to run, choices, limitations |

## Assumptions

- The starting domain is the exact host: `www.example.com` is external to `example.com`. Scheme and port are ignored.
- URL fragments, user names and passwords are removed; international host names are stored as punycode.
- A link repeated on one page counts once.
- Links to other hosts count in the ratio, but are not crawled and do not appear in the tree.
- If the start URL redirects to another host (for example to `www.`), the links there are external, so the crawl
  stops after that page. Enter the final address to crawl the whole site.
- Each page's outgoing links are stored in `pages.outgoing_links`; the API and UI show only their count.
- `maxDepth` is 0 to 5 (default 2). A job stops at 200 pages (`Crawl__MaxPagesPerJob`).
- A start page that fails or is not HTML fails the job; a child page that is not HTML has no links.
- A page over 2 MB is cut at 2 MB.

## Known limitations

- **SSRF:** the worker fetches any http(s) address, including internal ones. Not blocked.
- No outbox: a lost publish can leave a job `Failed` (at creation) or `Running` (child pages).
- A database outage longer than about 15 s sends in-flight messages to the dead-letter queue.
- No replay tool for the dead-letter queue, no robots.txt, no delay between requests to a site.
- No schema migrations, no authentication, no rate limit.
- No UI tests. `npm audit` still reports advisories in `react-router` 6
  and the Vite dev server; clearing them needs a major version upgrade.

## Priorities

**First:** the crawl rules with tests (correctness has the highest weight, and they need no infrastructure),
then storage with idempotency, the API, the worker with retries and dead-letter, the UI and Docker Compose.

**Cut:** cancel job (optional), SSE/SignalR (stretch).

**Next, with more time:** run the full system end to end in CI, add an outbox, block private
addresses (SSRF), add cancel, add a dead-letter replay tool.

## Use of AI

Built with Claude Code, following the assignment's "vibe coding" guidance: it proposed the design, which I
approved, and wrote the code and tests in small steps. Each step was staged, explained and discussed before it
was committed.
