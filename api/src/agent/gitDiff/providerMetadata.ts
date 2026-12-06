import type { AIMessage } from '../../ai-client';

/**
 * Request copy without OmniKey-only presentation metadata (`session_diff`, `progress_summary`).
 * Provider adapters map explicit fields today; this keeps snapshot metadata
 * out of every provider request even if an adapter ever forwards raw messages.
 */
export function stripProviderMetadata(messages: AIMessage[]): AIMessage[] {
  if (
    !messages.some(
      (m) =>
        m.session_diff !== undefined ||
        m.progress_summary !== undefined ||
        m.internal_instruction !== undefined,
    )
  )
    return messages;
  return messages.map((m) => {
    if (
      m.session_diff === undefined &&
      m.progress_summary === undefined &&
      m.internal_instruction === undefined
    )
      return m;
    // eslint-disable-next-line @typescript-eslint/no-unused-vars
    const { session_diff, progress_summary, internal_instruction, ...rest } = m;
    return rest;
  });
}
