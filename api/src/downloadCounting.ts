import type { Request, Response } from 'express';

// Conservative, transparent UA filter. This is not proof that remaining requests are human.
export const DOWNLOAD_AUTOMATION_UA =
  /bot|crawler|spider|slurp|facebookexternalhit|meta-webindexer|meta-externalagent|msh-pdfmin|arschiv|dataprovider\.com|virustotal|headless|lighthouse|pagespeed|uptimerobot|healthcheck/i;

export function isCountableDownload(req: Pick<Request, 'method' | 'headers'>): boolean {
  if (req.method !== 'GET') return false;
  const agent = req.headers['user-agent'];
  if (typeof agent !== 'string' || !agent.trim() || DOWNLOAD_AUTOMATION_UA.test(agent)) {
    return false;
  }
  const purpose = [req.headers.purpose, req.headers['sec-purpose'], req.headers['x-purpose']]
    .flat()
    .filter(Boolean)
    .join(' ');
  return !/prefetch|prerender|preview/i.test(purpose);
}

/** Count only a completed eligible response; never store IPs or user identifiers. */
export function countCompletedDownload(
  req: Pick<Request, 'method' | 'headers'>,
  res: Response,
  increment: () => Promise<void>,
  expectedStatus: 200 | 302 = 200,
): () => void {
  if (!isCountableDownload(req)) return () => {};
  let failed = false;
  res.once('error', () => {
    failed = true;
  });
  res.once('close', () => {
    if (!res.writableFinished) failed = true;
  });
  res.once('finish', () => {
    if (!failed && res.statusCode === expectedStatus && res.writableFinished) {
      void Promise.resolve()
        .then(increment)
        .catch(() => {
          /* Counting must not break downloads. */
        });
    }
  });
  return () => {
    failed = true;
  };
}
