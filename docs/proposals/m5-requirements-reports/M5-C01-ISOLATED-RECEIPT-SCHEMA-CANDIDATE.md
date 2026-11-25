# Isolated C01 receipt schema candidate

Development authorization: scoped isolated implementation only. No canonical migration or automatic production provisioning.

The SQL is `M5C01IsolatedReceiptSchema.CreateSql` in the candidate adapter; the disposable fixture applies it only after existing canonical migrations. Global operation key (normalized GUID N, ASCII binary), exact project/actor/version, immutable draft fingerprint and revision key are committed with revision/head. No canonical model registration. M4 must review final schema, foreign keys, deletion policy, index choices, global-vs-project operation scope and migration sequencing. No existing model or migration files changed.

Existing `BuildMind.M5.C01.IsolatedDraft.V1` includes generated revision identity and timestamp; regenerated metadata conflicts. M4's `BuildMind.Requirements.Replacement.V1` is a different draft profile. Do not silently substitute either or declare shared compatibility. Existing application orchestrator may reject replay before dispatch on a stale head; isolated port tests do not establish full HTTP idempotency. No production registration.

C01-14 is a real row-lock timeout, not a deadlock claim. C01-15/16 inject exceptions at EF transaction callbacks; real database state is checked using newly opened contexts. These are not actual network-disconnect or database-server-restart tests. Existing 9 C01 results verify the older protected repository; combined coverage needs unified-path acceptance. Missing receipt remains unknown, never fabricated success. The isolated table has no FK to the canonical revision table pending M4 type/collation review; reconciliation validates the exact stored project/revision through the canonical records. No shared data use.
