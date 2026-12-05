# Usage accounting

Usage remains local/self-hosted or in the existing account database. No usage is
sent to OmniKey maintainers. Existing usage-recording opt-out still applies.

## Counts, not prices

Existing `promptTokens`, `completionTokens`, `totalTokens` and `requests` response
fields retain their names. Totals, daily/model/provider buckets, and recent-session
summaries additionally expose:

- `cachedPromptTokens`: provider-reported cache reads, a subset of inclusive input.
- `cacheWritePromptTokens`: disjoint provider-reported cache creation input.
- `uncachedPromptTokens`: max(0, input - cache reads - cache writes).
- `reasoningTokens`: reasoning/thinking output, a subset of completion tokens.
- `unavailableUsageRequests`: attempts for which no usage was supplied. Such attempts
  have zero numeric contribution, but are not confirmed zero-token requests.

OpenAI input already includes cached reads. Its reasoning tokens already belong to
output; neither is added again. Anthropic input is uncached input + cache reads +
cache creation. Gemini output is visible candidate output + thought tokens; its
provider total is retained, or derived when absent. Gemini tool-use prompt tokens
are included in input. Gemini cache metadata is already a subset of input.
Normalized cache reads and writes are disjoint. Unsupported optional counts default
to zero. No monetary cost or cache savings is inferred without pricing data.

## Attribution and attempt identities

Async-local request context carries subscription, session (when applicable), and
purpose through agent tools. Memory, grouping, classification, authentication, image,
keyboard enhancement, scheduled-agent and normal agent work have distinct purposes.
SDK HTTP retries get independent UUIDs, even on error responses. Response bodies
pass through unchanged while usage is observed, including streaming final usage
and partial usage received before interruption. Logical adapter results are marked
so the existing agent/memory callbacks cannot double record them. An unscoped
external AIClient consumer must supply usage context or explicitly record usage.

OpenAI/Anthropic/open-model SDKs use their injectable fetch. The Google SDK version
in this repository has no public fetch option; a single transparent global fetch
wrapper delegates all calls unchanged except async-local Gemini attempts, which
are observed using the same transport reader. Calls outside a usage context are
not recorded. No retry, loop, execution-budget or file-reading policy is changed.

## Consistency and recovery

Each event is first written to a private local retry journal (file and directory
fsync on Unix). Its UUID is the existing usage table primary key. In one database
transaction, the recorder inserts the event and increments subscription and
owner-qualified session counters. Duplicates commit no additional changes. SQLite
writers are serialized in-process with IMMEDIATE transactions; database locking
protects other processes. PostgreSQL uses its primary-key uniqueness and atomic
counter increments. A session belonging to another subscription is rejected. Deleted helper sessions
have no remaining counter; their journaled usage still updates the subscription
ledger and retains the original session ID.

A failed transaction leaves the event journaled, logs the failure, and does not
retry the already-billable provider operation. Startup and a non-overlapping,
unref'ed 30-second timer replay the journal idempotently. Default directory:
`~/.omnikey/usage-outbox`; `OMNIKEY_USAGE_OUTBOX_DIR` can select a persistent volume.
Container/cloud deployments must mount durable storage there. Journal files contain
only attribution and usage, never prompts, API keys, or tool results. Protect and
retain that volume until replay succeeds. Unavailable-usage events do not increment
counters. With recording disabled, neither the ledger nor its counters is updated.

There is an unavoidable boundary between receiving provider usage and fsync of its
journal: abrupt process/machine loss in that window, unavailable provider usage,
or a full/unwritable journal volume cannot be reconstructed from token estimates.
Operator error logs identify accounting/storage failures; use provider billing
exports for reconciliation, not invented zero counts. A storage outage is not a
reason to replay a side-effecting provider request.

## Migration and historical compatibility

SQLite startup adds `reasoning_tokens INTEGER NOT NULL DEFAULT 0` and
`usage_available BOOLEAN NOT NULL DEFAULT 1`; PostgreSQL uses the existing model
sync/alter mechanism. Existing rows, IDs, totals, and counters are preserved. Legacy
rows predate unknown-usage tracking, so their availability default reflects the
previous recorded-usage convention, not retrospective provider verification.
Missing historical cache/reasoning data cannot be recovered safely. Past divergence
between counters and rows is not automatically rewritten: recording was optional,
helper calls were omitted, and no durable historical identity exists. Reconcile
historical inconsistencies separately with operator-approved provider records.

## Tests

Regression coverage includes Gemini synchronous/streaming reasoning, missing fields,
cache aggregation and legacy records, helper purposes, concurrent attribution,
SDK retries and error usage, Anthropic stream merging, migration preservation,
duplicate/concurrent event delivery, rollback after each counter failure, durable
replay, and cross-owner refusal. See `api/src/__tests__/usageRecorder.consistency.test.ts`,
`ai-client.adapters.test.ts`, and `usageRoutes.tokenMetrics.test.ts`.

Run `pnpm --filter omnikey-ai-api test` normally; no manual database environment
overrides are required. The Vitest setup creates a fresh temporary config, SQLite
database, and usage outbox for each test file, replacing inherited application
paths and credentials. Neither the runner nor application config loads `.env`
during tests. Application database/config access fails closed if setup is absent
or a path escapes the worker directory (including symlinks). Tests that need
file-backed application state must create it under `OMNIKEY_TEST_ROOT`.

PostgreSQL integration suites remain explicitly opt-in through `SKILLS_TEST_PG_URL`
or `SKILLS_TEST_PG_SOCKET`, which must identify a disposable test service; the
application `DATABASE_URL` is never used. `databaseIsolation.test.ts` launches real
Vitest workers with fake live targets and checks that destructive schema setup
leaves the sentinel database and config byte-for-byte unchanged.
