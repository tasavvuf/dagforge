# Dagforge — Dependency Graph & Distributed Task Orchestrator

**Repository:** <https://github.com/tasavvuf/dagforge>

A self-hosted, lightweight Airflow / GitHub Actions engine built with **.NET 9**.
Dagforge turns a declarative job graph into a lease-based, retry-aware execution
plan and is designed to expose the same domain engine to a REST API, a gRPC
worker fleet, and real-time log consumers.

> **Status: Phase 3 complete.**
> Phase 1 (domain model, DAG algorithms, execution planner) and Phase 2
> (EF Core 9/PostgreSQL persistence, atomic leasing, lease-expiry reaper) are
> done. Phase 3 ships the gRPC worker control plane, a SignalR live-log hub,
> and a concurrent worker node. The database runs on Neon, or on any
> PostgreSQL 16+ instance. REST endpoints and cron scheduling are next.

---

## 1. Solution layout

```
dagforge/
├── Dagforge.sln
├── Directory.Build.props          # strict nullable, net9.0, XML docs
├── global.json                    # SDK pin (9.0.100+, latest feature band)
├── .editorconfig
├── scripts/
│   └── seed-demo.sql              # diamond DAG with one flaky job
├── src/
│   ├── Dagforge.Domain/           # zero NuGet dependencies
│   │   ├── Primitives/
│   │   │   ├── Error.cs           # ErrorType + immutable Error record
│   │   │   └── Result.cs          # Result / Result<T> (no control-flow throws)
│   │   └── Workflows/
│   │       ├── WorkflowDefinition.cs
│   │       ├── JobDefinition.cs
│   │       ├── WorkflowRun.cs
│   │       ├── JobExecution.cs    # lease, heartbeat + retry state machine
│   │       ├── WorkflowStatuses.cs
│   │       └── DomainErrors.cs
│   ├── Dagforge.Application/
│   │   ├── Dag/                   # Kahn + 3-colour DFS
│   │   ├── Execution/             # WorkflowExecutionPlanner
│   │   ├── Leasing/               # atomic claim + reaper use cases
│   │   └── Workers/               # JobLifecycleService (heartbeat/log/result)
│   ├── Dagforge.Infrastructure/
│   │   ├── Persistence/
│   │   │   ├── DagforgeDbContext.cs
│   │   │   ├── DagforgeDbContextFactory.cs
│   │   │   ├── PostgresConnectionString.cs # key/value or postgresql:// URL
│   │   │   ├── Configurations/             # Fluent API, snake_case schema
│   │   │   ├── Migrations/                 # InitialCreate
│   │   │   └── Repositories/
│   │   │       ├── JobLeaseRepository.cs   # FOR UPDATE SKIP LOCKED
│   │   │       ├── LeaseReaperRepository.cs
│   │   │       └── JobExecutionRepository.cs # advisory-locked callbacks
│   │   ├── BackgroundServices/
│   │   │   └── LeaseExpirationReaperService.cs
│   │   └── InfrastructureServiceCollectionExtensions.cs
│   ├── Dagforge.Contracts/        # orchestrator.proto → server + client stubs
│   ├── Dagforge.Api/              # ASP.NET Core host (gRPC + SignalR)
│   │   ├── Grpc/OrchestratorGrpcService.cs
│   │   ├── Hubs/ExecutionHub.cs
│   │   └── Realtime/ExecutionLogEvent.cs
│   └── Dagforge.Worker/           # concurrent worker console host
│       ├── WorkerNodeService.cs
│       ├── WorkerOptions.cs
│       ├── Execution/JobExecutionRunner.cs
│       ├── Logging/LogStreamSession.cs
│       └── Simulation/JobSimulationPlan.cs
└── tests/
    └── Dagforge.Tests/            # xUnit + FluentAssertions 6.12.2
        ├── Application/
        ├── Domain/
        ├── Infrastructure/        # model + PostgreSQL integration tests
        ├── Worker/                # payload parsing + option validation
        └── Support/
```

---

## 2. Exact scaffolding commands

### 2.1 Prerequisites

The machine used for this build had no .NET SDK, so .NET 9 was installed
user-locally (no root):

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
chmod +x /tmp/dotnet-install.sh
/tmp/dotnet-install.sh --channel 9.0 --install-dir "$HOME/.dotnet" --no-path
export PATH="$HOME/.dotnet:$PATH"
dotnet --version   # 9.0.321
```

### 2.2 Phase 1 commands (already executed)

```bash
cd dagforge

dotnet new sln -n Dagforge

dotnet new classlib -n Dagforge.Domain         -o src/Dagforge.Domain         -f net9.0
dotnet new classlib -n Dagforge.Application    -o src/Dagforge.Application    -f net9.0
dotnet new classlib -n Dagforge.Infrastructure -o src/Dagforge.Infrastructure -f net9.0
dotnet new xunit    -n Dagforge.Tests          -o tests/Dagforge.Tests        -f net9.0

rm -f src/Dagforge.Domain/Class1.cs \
      src/Dagforge.Application/Class1.cs \
      src/Dagforge.Infrastructure/Class1.cs \
      tests/Dagforge.Tests/UnitTest1.cs

dotnet sln add src/Dagforge.Domain src/Dagforge.Application \
               src/Dagforge.Infrastructure tests/Dagforge.Tests

dotnet add src/Dagforge.Application    reference src/Dagforge.Domain
dotnet add src/Dagforge.Infrastructure reference src/Dagforge.Application
dotnet add tests/Dagforge.Tests reference src/Dagforge.Domain \
                                          src/Dagforge.Application \
                                          src/Dagforge.Infrastructure

# FluentAssertions 6.12.2 is the last Apache-2.0 release (7+ is licensed).
dotnet add tests/Dagforge.Tests package FluentAssertions --version 6.12.2
```

### 2.3 Phase 2 commands (already executed)

```bash
# Persistence stack pinned to the .NET 9 servicing band.
dotnet add src/Dagforge.Infrastructure package Npgsql.EntityFrameworkCore.PostgreSQL --version 9.0.4
dotnet add src/Dagforge.Infrastructure package Microsoft.EntityFrameworkCore          --version 9.0.23
dotnet add src/Dagforge.Infrastructure package Microsoft.EntityFrameworkCore.Relational --version 9.0.23
dotnet add src/Dagforge.Infrastructure package Microsoft.EntityFrameworkCore.Design     --version 9.0.23
dotnet add src/Dagforge.Infrastructure package Microsoft.Extensions.Hosting.Abstractions --version 9.0.23
dotnet add src/Dagforge.Infrastructure package Microsoft.Extensions.Logging.Abstractions --version 9.0.23

# Local tool manifest for migrations.
dotnet new tool-manifest
dotnet tool install dotnet-ef --version 9.0.23

export DAGFORGE_CONNECTION="Host=127.0.0.1;Port=5432;Database=dagforge;Username=postgres;Password=postgres"
dotnet ef migrations add InitialCreate \
  --project src/Dagforge.Infrastructure \
  --startup-project src/Dagforge.Infrastructure \
  --output-dir Persistence/Migrations
dotnet ef database update \
  --project src/Dagforge.Infrastructure \
  --startup-project src/Dagforge.Infrastructure
```

### 2.4 Phase 3 commands (already executed)

```bash
dotnet new web     -n Dagforge.Api       -o src/Dagforge.Api       -f net9.0
dotnet new worker  -n Dagforge.Worker    -o src/Dagforge.Worker    -f net9.0
dotnet new classlib -n Dagforge.Contracts -o src/Dagforge.Contracts -f net9.0

dotnet sln add src/Dagforge.Api src/Dagforge.Worker src/Dagforge.Contracts

dotnet add src/Dagforge.Api reference \
  src/Dagforge.Application src/Dagforge.Infrastructure src/Dagforge.Contracts
dotnet add src/Dagforge.Worker    reference src/Dagforge.Contracts
dotnet add tests/Dagforge.Tests   reference src/Dagforge.Worker

dotnet add src/Dagforge.Api package Grpc.AspNetCore --version 2.66.0
dotnet add src/Dagforge.Api package Grpc.AspNetCore.Server.Reflection --version 2.66.0
dotnet add src/Dagforge.Worker package Grpc.Net.Client --version 2.66.0
dotnet add src/Dagforge.Contracts package Google.Protobuf --version 3.28.3
dotnet add src/Dagforge.Contracts package Grpc.Core.Api --version 2.66.0
dotnet add src/Dagforge.Contracts package Grpc.Tools --version 2.66.0
```

`Dagforge.Contracts` is a proto-only project; its `.csproj` carries
`<Protobuf Include="Protos\orchestrator.proto" GrpcServices="Both" />`, so the
same file generates the server base class and the client stub.

---

## 3. Domain model and invariants

### 3.1 `Result<T>` instead of exceptions

`Error` carries a stable `Code` (`dag.cycle`, `execution.invalid-transition`, …),
a human-readable `Message`, and an `ErrorType` used by the future API layer to
map to HTTP/gRPC statuses. `Result<T>.Value` throws only on programmer misuse
(reading the value of a failed result), never for expected domain failures.

### 3.2 State machines

`JobExecution` owns a frozen transition table:

| From | Allowed to |
|---|---|
| `Blocked` | `Ready`, `Skipped` |
| `Ready` | `Leased`, `Skipped` |
| `Leased` | `Running`, `Ready` (lease reclaimed), `Failed` (attempts exhausted) |
| `Running` | `Succeeded`, `Failed` (attempts exhausted), `Ready` (retry) |
| `Succeeded` / `Failed` / `Skipped` | terminal |

Consequences enforced by the entity itself:

* A `Blocked` job **cannot** jump to `Running`; it must pass through `Ready`
  and `Leased`.
* `Fail()` is only legal from `Running`. This was caught by a unit test: the
  initial implementation allowed `Blocked → Ready` via a retry and therefore
  silently unlocked a job that never ran.
* `AttemptCount` increments when a lease is granted. With `MaxRetries = N`,
  a job gets `N + 1` attempts.
* `LeaseExpiresAt` is UTC. `Start()` refuses an expired lease;
  `RequeueIfLeaseExpired()` reclaims it and either retries or fails.

`WorkflowRun` follows `Pending → Running → Succeeded | Failed | Cancelled`
(`Pending → Cancelled` is also legal). `TryComplete()` only finalizes when every
execution is terminal.

`JobExecution.MaxRetries` is snapshotted from the definition at run creation so
an in-flight run stays deterministic if the definition is edited.

---

## 4. DAG algorithms

### 4.1 Kahn's algorithm (acyclicity + topological order)

`DagValidationService.TopologicalSort` builds adjacency lists from
`JobDefinition.DependencyIds`, tracks in-degrees, and drains a
`PriorityQueue<Guid, string>` keyed by `TaskKey`. Nodes that never reach
in-degree zero are part of (or downstream of) a cycle.

* Time: `O(V + E)`
* Space: `O(V + E)`
* Deterministic: simultaneous candidates are dequeued in ordinal `TaskKey`
  order, so the same graph always yields the same plan.

### 4.2 Three-colour DFS (exact cycle path)

When Kahn finds a cycle, `TryFindCycle` runs a recursive DFS with
`Unvisited` / `Visiting` / `Visited` colours. A grey target is a back edge;
the cycle is the slice of the recursion stack starting at that target.
`FormatCycle` renders it with task keys and closes the loop:

```
Dependency cycle detected: build -> deploy -> fetch -> build.
```

The DFS is depth-guarded at 10,000 frames; Kahn remains the authoritative
acyclicity test, so a pathological depth falls back to a path-less error
instead of risking a stack overflow.

Validation also rejects: empty workflows, duplicate task keys, duplicate job
ids (corrupt persistence), unknown dependencies, and direct self-loops.

### 4.3 `EvaluateReadyJobs(run)`

`WorkflowExecutionPlanner` walks the graph in topological order and, for every
`Blocked` execution:

1. If **any** parent is `Failed` or `Skipped` → `Skip` the job with a reason
   naming the upstream task.
2. Else if **all** parents are `Succeeded` (vacuously true for roots) →
   `MarkReady`.
3. Otherwise leave it blocked.

Because parents are always visited before children, a single pass cascades
skips through arbitrarily deep chains. The pass is idempotent and only accepts
a `Running` workflow. It returns `ExecutionEvaluation` with the unlocked and
skipped executions plus remaining counts.

---

## 5. Persistence, leasing and reaping

### 5.1 Relational model

`DagforgeDbContext` maps the aggregates with Fluent API only; the domain
entities contain no EF attributes or `DbContext` types.

| Table | Notes |
|---|---|
| `workflow_definitions` | one row per DAG blueprint |
| `job_definitions` | `dependency_ids` is a PostgreSQL `uuid[]`; unique `(workflow_definition_id, task_key)` |
| `workflow_runs` | `status` stored as a string; indexed by `(status, created_at)` |
| `job_executions` | lease state; indexed by `(status, lease_expires_at)` and `(status, created_at, id)` |

`JobExecution` carries a shadow `uint xmin` mapped to PostgreSQL's system
column. It is a real optimistic-concurrency token (EF adds `WHERE xmin = …`
to updates) but is deliberately **not** emitted by the migration, because
PostgreSQL owns that column.

### 5.2 Atomic job acquisition

`IJobLeaseRepository.TryAcquireNextReadyJobAsync(workerId, leaseDuration)`
returns a self-contained `JobLease`, or `null` when nothing is ready. The
PostgreSQL implementation claims work in one transaction:

```sql
SELECT e.id, j.task_key, j.command_payload, j.timeout_seconds
FROM job_executions AS e
JOIN job_definitions AS j ON j.id = e.job_definition_id
WHERE e.status = 'Ready'
ORDER BY e.created_at, e.id
LIMIT 1
FOR UPDATE OF e SKIP LOCKED;
```

1. `FOR UPDATE OF e` locks exactly one ready row; `SKIP LOCKED` makes a
   competing orchestrator skip it and take the next one instead of blocking.
2. The locked row is loaded through EF and passed to the domain
   `JobExecution.Lease(...)` transition, so every state invariant — including
   `AttemptCount++` — is preserved.
3. `SaveChanges` writes the update while the lock is held, then the
   transaction commits. Two workers can never receive the same execution.

Claims are FIFO by `(created_at, id)`. An attempt is consumed at lease time,
so `MaxRetries = N` still yields exactly `N + 1` executions.

### 5.3 Lease-expiry reaper

`LeaseExpirationReaperService` is a `BackgroundService` driven by a
`PeriodicTimer`:

```text
every 5 s:
  create a DI scope
  find runs holding Leased/Running executions with lease_expires_at < now
  for each run: RequeueIfLeaseExpired on every expired execution
  EvaluateReadyJobs  -> cascade skips
  TryComplete        -> finalize run
  SaveChanges
  log a report; on transient failure, retry on the next tick
```

`ExpiredLeaseReaper` lives in the application layer and depends on
`ILeaseReaperRepository`, so retry, terminal-failure, and cascade-skip rules
are unit-tested without a database. Two important invariants:

* **Both `Leased` and `Running` are reclaimable.** A worker that acknowledges
  a job and then dies leaves a `Running` execution behind; ignoring it would
  strand the run forever.
* **Reaping does not increment `AttemptCount`.** The attempt was already
  consumed when the lease was granted. Incrementing again would silently
  shorten every retry budget by one.

A run that has a failed execution finalizes as `Failed`; jobs blocked behind
it become `Skipped` in the same pass. Runs that are no longer `Running` are
ignored, so a cancelled run can never be resurrected by a stale lease.

### 5.4 Composition

```csharp
services.AddDagforgeInfrastructure(connectionString);
```

registers the `DbContext`, both repositories, the application use cases
(validation, planner, reaper), and the hosted reaper. Workers only need the
`IJobLeaseRepository` port; they never touch EF.

Before exposing jobs to workers, a run is materialized and its roots are made
ready with the Phase 1 planner:

```csharp
var run = WorkflowRun.Create(definition, now).Value;
run.Start(now);
planner.EvaluateReadyJobs(run);
// persist definition + run, then workers can lease Ready executions
```

---

## 6. Worker control plane (Phase 3)

### 6.1 Protocol surface

`Protos/orchestrator.proto` defines four RPCs, all keyed by UUID strings:

| RPC | Shape | Purpose |
|---|---|---|
| `RequestWork` | unary | claim the oldest ready execution, or report an empty queue |
| `SendHeartbeat` | unary | extend the lease of a job the caller owns |
| `StreamLogs` | client streaming | append stdout/stderr chunks as they are produced |
| `ReportCompletion` | unary | finish the attempt and advance the DAG |

The assignment carries everything needed to run without another database
round-trip: task key, command payload, timeout, attempt number and current
lease expiry. Domain failures are translated centrally:
`Validation → InvalidArgument`, `NotFound → NotFound`,
`Conflict → FailedPrecondition`, `Forbidden → PermissionDenied`.

### 6.2 Claim → execute → complete

```text
worker                                    control plane
  │ RequestWork(workerId, leaseSeconds) ───────►│
  │                                            │ SELECT … FOR UPDATE SKIP LOCKED
  │                                            │ JobExecution.Lease()  (attempt++)
  │◄──────────── assignment + lease_expires_at │
  │                                            │
  │ simulate task ── StreamLogs(chunk) ───────►│ append log, broadcast to run group
  │               ── SendHeartbeat ───────────►│ RenewLease (monotonic expiry)
  │                                            │
  │ ReportCompletion(succeeded, exitCode) ────►│ Complete/Fail → EvaluateReadyJobs
  │                                            │ TryComplete → unlock/skip downstream
  │◄──────── status, run status, unlocked ─────│
```

`ReportCompletion` is the only callback that mutates the graph. On success it
runs the planner in the same transaction, so downstream jobs become `Ready`
immediately; the response lists their task keys. On a failure with retry budget
left the execution returns to `Ready`; on a terminal failure the planner
cascade-skips dependents and the run finalizes as `Failed`.

### 6.3 Ownership, heartbeats and lease loss

`JobExecution.RenewLease(workerId, now, duration)` only succeeds when the
execution is still `Leased`/`Running`, the caller owns the lease, and the lease
has not already expired. The expiry is monotonic: a shorter renewal never
shrinks a lease that already extends further.

The worker renews every 5 seconds against a 60-second lease. A rejected
heartbeat (ownership lost, expired, job already terminal) cancels the local
attempt instead of reporting into a lease the worker no longer holds. The
reaper then requeues the job, or fails it when the retry budget is exhausted.
Cancelling the heartbeat loop during normal completion is not treated as lease
loss.

### 6.4 Log streaming and SignalR

Each attempt opens one client-streaming call. A gRPC request stream forbids
concurrent writes, so `LogStreamSession` serializes chunks with a semaphore and
degrades to "logs dropped" if the stream breaks; the result is still reported
over the unary call.

The API appends every chunk under the execution's advisory lock and publishes
`ExecutionLog` to the SignalR group `run:{workflowRunId}`. Browsers join with
`JoinRun(runId)` on `/hubs/executions`; completion publishes `JobCompleted`.
A run therefore streams only its own output to its own subscribers.

### 6.5 Callback serialization

Heartbeats, log chunks and completion for the same job may arrive on different
gRPC connections. `JobExecutionRepository.ExecuteWithExecutionLockAsync` wraps
each callback in a transaction and takes
`pg_advisory_xact_lock(hashtextextended(execution_id, 0))`. Callbacks for one
execution apply in order and cannot trip the `xmin` optimistic-concurrency
token; callbacks for different executions still run in parallel. The lock is
released automatically when the transaction commits or rolls back.

### 6.6 Concurrency and simulation

`WorkerNodeService` acquires a semaphore permit **before** polling, so a worker
never claims work it cannot run; the permit is released by the job task itself.
With `MaxConcurrentTasks = 4`, one worker runs up to four jobs and stops
polling while all slots are busy. Multiple worker processes can share the queue
safely thanks to `SKIP LOCKED`.

The worker intentionally does not execute shell commands or call webhooks. It
simulates them so the orchestration path can be exercised safely:

```json
{
  "type": "shell",
  "command": "dotnet test",
  "duration_seconds": 6,
  "failure_rate": 0.2
}
```

* `type` — `shell` (default), `webhook`, or `noop`; only affects log output.
* `duration_seconds` — simulated wall clock (default 3 s, capped at 1 h).
* `failure_rate` — probability in `[0,1]` that the attempt fails.
* Unknown keys are ignored and legacy `{"command":"echo ok"}` payloads keep
  working.

---

## 7. Test coverage (74 Phase 1 + 21 Phase 2 + 32 Phase 3 tests)

`dotnet test` result (no database required):

```
Passed! - Failed: 0, Passed: 119, Skipped: 8, Total: 127
```

With `DAGFORGE_TEST_DB` pointing at a disposable PostgreSQL database, the
eight integration tests also run:

```
Passed! - Failed: 0, Passed: 127, Skipped: 0, Total: 127
```

| Area | Proven behaviour |
|---|---|
| Diamond DAG | `build → {lint, unit-tests} → publish`; `publish` stays `Blocked` after only one branch succeeds, unlocks only after both |
| Cycles | direct self-loop rejected; 3-node cycle rejected by Kahn **and** DFS with exact path `build -> deploy -> fetch -> build` |
| Cascade | terminal failure of `build` marks `lint`, `unit-tests`, and `publish` as `Skipped`; run finalizes as `Failed` |
| Retries | failure with budget returns to `Ready` without skipping downstream; exhausted budget becomes terminal `Failed` |
| Leases | expiry rejects `Start`; sweeper requeues or fails based on remaining attempts |
| State guards | `Blocked → Running`, `Ready → Running`, `Leased → Succeeded` all rejected with actionable errors; terminal states immutable |
| Validation | empty workflow, duplicate keys, unknown dependency, invalid task key, invalid JSON payload, retry/timeout bounds |
| Lifecycle | run start/cancel/finalize rules, UTC normalization, one execution per job |
| EF model | snake_case tables, `uuid[]` edges, string statuses, `(status, lease_expires_at)` index, shadow `xmin` token, cascade deletes |
| Reaper rules | empty pass, retry requeue, terminal failure, cascade skip, run completion, active leases untouched, vanished runs tolerated |
| PostgreSQL leasing | one claim per ready job, FIFO, attempt increment, two concurrent workers never receive the same execution |
| PostgreSQL reaping | expired `Leased`/`Running` recovery, retry budget preserved across a reap, re-claim yields attempt 2, exhausted lease fails the run and skips downstream |
| Heartbeats | owner-only renewal, monotonic expiry, expired lease rejected, attempts not consumed, foreign worker cannot log or complete |
| Worker callbacks | log append, completion unlocks downstream, run finalizes with the last job, unknown execution is `NotFound` |
| Advisory lock | parallel log chunks for one execution all persist; a completion under lock advances the DAG atomically |
| Callback rollback | completing a cancelled run is rejected and leaves lease, logs and completion timestamp untouched |
| Worker simulation | legacy payload defaults, explicit duration/failure rate, malformed JSON fallback, clamping, failure threshold |
| Worker options | heartbeat must be shorter than the lease, positive concurrency, non-blank orchestrator address |

Test-only rehydration (`JobDefinition.Rehydrate`, `WorkflowDefinition.Rehydrate`)
is `internal` and exposed through `InternalsVisibleTo("Dagforge.Tests")`.
It exists so tests can simulate corrupt persisted graphs that the definition-time
guards would otherwise prevent — the validator must still catch them.

---

## 8. Build & run

```bash
export PATH="$HOME/.dotnet:$PATH"
cd dagforge

dotnet build Dagforge.sln -c Release
dotnet test  Dagforge.sln -c Release   # 119 run, 8 skipped without a database
```

Both complete with **0 warnings, 0 errors** (nullable warnings are promoted to
errors via `Directory.Build.props`); `dotnet format --verify-no-changes` is
clean.

### 8.1 Database: Neon (or local PostgreSQL)

Create a project and copy the **pooled** connection string from the Neon
console (or use `neon projects create` / `neon connection-string`):

```bash
export DAGFORGE_CONNECTION="postgresql://user:password@ep-xxxx-pooler.c-2.<region>.aws.neon.tech/dagforge?sslmode=require&channel_binding=require"

dotnet tool restore
dotnet ef database update \
  --project src/Dagforge.Infrastructure \
  --startup-project src/Dagforge.Infrastructure
```

Both the `postgresql://` URL form and the Npgsql key/value form are accepted;
`PostgresConnectionString.Normalize` converts the URL before Npgsql sees it.
The same value can be supplied as `ConnectionStrings:Dagforge` or
`DATABASE_URL`. Local PostgreSQL works identically with a key/value string.

### 8.2 Run the control plane and a worker

```bash
# terminal 1 — gRPC on :5051 (HTTP/2), SignalR + health on :5050
dotnet run --project src/Dagforge.Api

# terminal 2 — seeds a diamond DAG with one 20%-flaky job
psql "$DAGFORGE_CONNECTION" -f scripts/seed-demo.sql
dotnet run --project src/Dagforge.Worker
```

The API exposes:

* `GET http://localhost:5050/health` — process + database reachability.
* `http://localhost:5050/hubs/executions` — SignalR hub; call `JoinRun(runId)`
  to receive `ExecutionLog` and `JobCompleted` events for one run.
* gRPC reflection on `:5051` (for example `grpcurl -plaintext localhost:5051 list`).

Expected worker output:

```text
Worker tasavvuf-1a2b3c polling http://localhost:5051 with 4 concurrent slots (lease 60s, heartbeat 5s).
Starting build (execution …, attempt 1, lease 60s): shell: dotnet build.
Execution … (build) reported Succeeded; run … is Running. Unlocked: [lint, unit-tests].
Starting lint (execution …, attempt 1, lease 60s): shell: dotnet format --verify-no-changes.
Starting unit-tests (execution …, attempt 1, lease 60s): shell: dotnet test.
Execution … (unit-tests) reported Succeeded; run … is Running. Unlocked: [publish].
Starting publish (execution …, attempt 1, lease 60s): webhook POST https://hooks.example.test/dagforge.
Execution … (publish) reported Succeeded; run … is Succeeded.
```

Polling, lease length, heartbeat cadence, default duration and concurrency are
configurable through `Worker:*` settings or `Worker__…` environment variables;
see `.env.example`.

### 8.3 Integration tests

The PostgreSQL tests truncate every table, so point them at a **disposable**
database — the safest option is a separate Neon branch:

```bash
neon branches create --name test
export DAGFORGE_TEST_DB="postgresql://user:password@ep-yyyy-pooler.c-2.<region>.aws.neon.tech/dagforge?sslmode=require&channel_binding=require"
dotnet test Dagforge.sln           # 127 run, 0 skipped
```

Without the variable the eight database facts are reported as skipped, which
keeps the default suite dependency-free.

---

## 9. Next phase

1. REST endpoints for definitions, runs, and manual triggers (reusing the same
   `Result<T>` → HTTP mapping).
2. Scheduled runs from `CronSchedule`, plus cancellation that skips in-flight
   executions and revokes their leases.
3. Worker authentication (mTLS or signed worker tokens) and per-run output
   retention.
4. Container packaging and a compose file (API + N workers + PostgreSQL).
