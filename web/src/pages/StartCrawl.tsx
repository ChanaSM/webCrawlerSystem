import { FormEvent, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { createJob } from '../api';
import { errorText } from '../format';

export function StartCrawl() {
  const navigate = useNavigate();
  const [url, setUrl] = useState('');
  const [maxDepth, setMaxDepth] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setSubmitting(true);
    setError(null);
    try {
      const { jobId } = await createJob(url.trim(), maxDepth === '' ? undefined : Number(maxDepth));
      navigate(`/jobs/${jobId}`);
    } catch (e) {
      setError(errorText(e));
      setSubmitting(false);
    }
  }

  return (
    <div className="narrow">
      <h1>Start Crawl</h1>
      <form className="card" onSubmit={submit}>
        <label>
          URL
          <input type="url" required placeholder="https://example.com" value={url} onChange={(e) => setUrl(e.target.value)} />
        </label>
        <label>
          Max depth (optional, 0-5, default 2)
          <input type="number" min={0} max={5} step={1} value={maxDepth} onChange={(e) => setMaxDepth(e.target.value)} />
        </label>
        <button type="submit" className="primary" disabled={submitting}>
          {submitting ? 'Starting...' : 'Start Crawl'}
        </button>
      </form>
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}
