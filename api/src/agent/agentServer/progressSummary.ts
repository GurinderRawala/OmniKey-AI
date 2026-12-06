import type { AITool } from '../../ai-client';

const MAX_PROGRESS_SUMMARY_WORDS = 150;

/**
 * Applies the same safety boundary to live and replayed progress summaries.
 * The persisted assistant payload is untrusted display input: normalize it,
 * remove markup, redact common credential shapes, and enforce the wire limit.
 */
export function sanitizeProgressSummary(text: string): string | null {
  const oneParagraph = text
    .replace(/```[\s\S]*?```/g, ' ')
    .replace(/<[^>]+>/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  if (!oneParagraph) return null;

  const redacted = oneParagraph
    .replace(
      /\b(api[_-]?key|access[_-]?token|auth[_-]?token|password|secret)\s*[:=]\s*([^\s,;]+)/gi,
      '$1=[REDACTED]',
    )
    .replace(/\bsk-[A-Za-z0-9_-]{12,}\b/g, '[REDACTED]');
  const words = redacted.split(/\s+/);
  return words.length > MAX_PROGRESS_SUMMARY_WORDS
    ? `${words.slice(0, MAX_PROGRESS_SUMMARY_WORDS).join(' ')}…`
    : redacted;
}

/** Extracts only the deliberately user-visible summary tag. */
export function extractProgressSummary(content: string): string | null {
  const match = content.match(/<progress_summary[^>]*>([\s\S]*?)<\/progress_summary>/i);
  return match?.[1] ? sanitizeProgressSummary(match[1]) : null;
}

/** A progress-only response is never a task result, even inside final_answer. */
export function isProgressOnlyResponse(content: string): boolean {
  let found = false;
  const remainder = content.replace(
    /<progress_summary\b[^>]*>[\s\S]*?(?:<\/progress_summary\s*>|$)/gi,
    () => {
      found = true;
      return '';
    },
  );
  return found && !remainder.replace(/<\/?final_answer\b[^>]*>/gi, '').trim();
}

export const REPORT_PROGRESS_TOOL: AITool = {
  name: 'report_progress',
  description:
    'Report a concise user-visible milestone grounded in observed results, then continue the task. Do not report routine commands, private reasoning, credentials, or a final answer. Call alongside the next work tool when possible.',
  parameters: {
    type: 'object',
    properties: {
      summary: {
        type: 'string',
        maxLength: 6000,
        description:
          'One paragraph describing the finding, completed work, or blocker and the next step. Maximum 150 words.',
      },
    },
    required: ['summary'],
    additionalProperties: false,
  },
};

export function validateProgressReport(value: unknown): string | null {
  return typeof value === 'string' && value.length <= 6000 ? sanitizeProgressSummary(value) : null;
}

/** Only accepted tool results are replayed, never unexecuted call arguments. */
export function progressReportFromResult(content: string): string | null {
  try {
    const result = JSON.parse(content);
    return result?.ok === true ? validateProgressReport(result.summary) : null;
  } catch {
    return null;
  }
}

/** Only adapter-labelled public text is eligible. Reject structured payloads
 * and code rather than stripping their wrappers and displaying their contents. */
export function publicToolProgress(value: unknown): string | null {
  if (typeof value !== 'string' || /<[^>]*>|```/.test(value)) return null;
  return validateProgressReport(value);
}
