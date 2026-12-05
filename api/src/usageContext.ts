import { AsyncLocalStorage } from 'node:async_hooks';
import { randomUUID } from 'node:crypto';
import type { TokenUsagePayload, UsageMode } from './usageRecorder';

export interface UsageContext {
  subscriptionId: string;
  sessionId?: string;
  mode: UsageMode;
}
export const usageContext = new AsyncLocalStorage<UsageContext>();
export interface UsageAttempt {
  id: string;
  provider: string;
  model: string;
  usage?: TokenUsagePayload;
  transportObserved?: boolean;
  recordingEnabled?: boolean;
}
export const usageAttempt = new AsyncLocalStorage<UsageAttempt>();
export function captureUsage<T extends TokenUsagePayload | undefined>(usage: T): T {
  const attempt = usageAttempt.getStore();
  if (attempt && usage) attempt.usage = usage;
  return usage;
}
export function withUsageContext<T>(context: UsageContext, run: () => T): T {
  return usageContext.run(context, run);
}
export function withUsagePurpose<T>(mode: UsageMode, run: () => T): T {
  const parent = usageContext.getStore();
  return parent ? usageContext.run({ ...parent, mode }, run) : run();
}
export function newUsageAttempt(provider: string, model: string): UsageAttempt {
  return { id: randomUUID(), provider, model };
}
