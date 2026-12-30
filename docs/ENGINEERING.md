# Engineering decisions

## Attendance register with explicit corrections

The domain layer separates business invariants from infrastructure. Mutations and snapshots are protected by a process-local lock; this is not distributed concurrency control. The regression executable covers accepted operations, invalid operations and preservation of important state.

## Boundaries

In-memory only. No production UI, authentication, authorization, durable database, distributed transactions, or integration testing. No genuine personal information. Legacy archive source and assets are not included or claimed as original work.

## Migration plan

Establish source rights and dependency inventory; restore on a suitable Windows environment; replace credentials; introduce database constraints and transactions, user authorization, audit evidence, integration checks and an accessible interface. Verify before deploying.
