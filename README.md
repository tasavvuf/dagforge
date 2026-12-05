# Dagforge — Dependency Graph & Distributed Task Orchestrator

**Repository:** <https://github.com/tasavvuf/dagforge>

Dagforge is a self-hosted, lightweight Airflow / GitHub Actions engine built with
**.NET 9**. It turns a declarative job graph into a lease-based, retry-aware
execution plan and exposes the same domain engine through four surfaces:

* a **REST control plane** for definitions, manual triggers and run inspection;
* a **gRPC worker fleet** that claims work with `FOR UPDATE SKIP LOCKED`;
* a **SignalR live-log hub** grouped per workflow run;
* a **React + Vite workspace** with Neon Auth sign-in, a header workflow
  switcher, an interactive React Flow DAG editor, run history, and a live
  execution inspector.

> **Status: Phase 5 complete.**
> Phase 1 (domain model, DAG algorithms, execution planner) and Phase 2
> (EF Core 9/PostgreSQL persistence, atomic leasing, lease-expiry reaper) are
> done. Phase 3 ships the gRPC worker control plane, a SignalR live-log hub and
> a concurrent worker node. Phase 4 adds the REST API, a live DAG visualizer,
> multi-stage Dockerfiles and a Compose stack with **PostgreSQL 17 + one API +
> three worker replicas**. Phase 5 adds Managed Better Auth (Neon Auth) with
> per-user workflow isolation, a React Flow DAG editor, run history, a live
> execution inspector and an idempotent demo seed.

## Quick start (Docker Compose)

```bash
git clone https://github.com/tasavvuf/dagforge.git
cd dagforge
docker compose up --build
```

Open **<http://localhost:5050>**. The dashboard now starts with a sign-in
screen. Create an account, or seed the demo accounts first:

```bash
DAGFORGE_API_BASE=http://localhost:5050 \
DAGFORGE_ORIGIN=http://localhost:5050 \
node deploy/seed/seed-demo.mjs
```

Then sign in with one of the accounts below. Each account only sees its own
workflows. Pick a workflow in the header switcher and press **▶ Run**; the
React Flow canvas colours in as the three worker containers stream logs over
SignalR.

### Demo accounts

| Email | Password | Seeded workflows |
|---|---|---|
| `demo@dagforge.dev` | `DagforgeDemo!2026` | `release-pipeline`, `nightly-etl`, `fanout-merge` |
| `operator@dagforge.dev` | `DagforgeOperator!2026` | `ops-healthcheck` |

> Demo accounts are created by `deploy/seed/seed-demo.mjs`. Change the
> passwords before exposing a deployment to untrusted users; the seed script
> only creates them when they do not exist, so it never overwrites a changed
> password.

If your Compose version ignores `deploy.replicas`, use:

```bash
docker compose up --build --scale orchestrator-worker=3
```

| DAG editor | Execution inspector |
| --- | --- |
| ![Dagforge DAG editor](docs/screenshots/live-dag.jpg) | ![Dagforge execution inspector](docs/screenshots/live-terminal.jpg) |

The header's **Run History** tab lists every run; selecting one projects its
statuses, durations and logs back onto the canvas.

![Dagforge run history](docs/screenshots/run-history.jpg)

---

## 1. Solution layout

```
dagforge/
├── Dagforge.sln
├── Directory.Build.props          # strict nullable, net9.0, XML docs
├── global.json                    # SDK pin (9.0.100+, latest feature band)
├── .editorconfig
├── .dockerignore
├── docker-compose.yml             # PostgreSQL 17 + API + 3 worker replicas
├── docs/
│   └── screenshots/               # dashboard captures used by this README
├── deploy/
│   ├── render/                    # single-image API + worker for Render
│   └── seed/seed-demo.mjs         # auth-aware demo accounts + workflows
├── frontend/                      # React + Vite dashboard
│   ├── index.html
│   ├── package.json
│   ├── vite.config.ts             # builds into src/Dagforge.Api/wwwroot
│   └── src/
│       ├── App.tsx                # catalog, draft, runs, SignalR, shortcuts
│       ├── styles.css             # hairline dark design system
│       ├── components/            # TopBar, FlowCanvas, DagNode, Inspector, ...
│       └── lib/                   # api, auth, config, dag, format, signalr, toast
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
│   │   ├── Workers/               # JobLifecycleService (heartbeat/log/result)
│   │   └── Workflows/             # WorkflowManagementService + repository port
│   ├── Dagforge.Infrastructure/
│   │   ├── Persistence/
│   │   │   ├── DagforgeDbContext.cs
│   │   │   ├── DagforgeDbContextFactory.cs
│   │   │   ├── PostgresConnectionString.cs # key/value or postgresql:// URL
│   │   │   ├── Configurations/             # Fluent API, snake_case schema
│   │   │   ├── Migrations/                 # InitialCreate + AddWorkflowOwnership
│   │   │   └── Repositories/
│   │   │       ├── JobLeaseRepository.cs   # FOR UPDATE SKIP LOCKED
│   │   │       ├── LeaseReaperRepository.cs
│   │   │       ├── JobExecutionRepository.cs # advisory-locked callbacks
│   │   │       └── WorkflowRepository.cs     # definitions + runs for REST
│   │   ├── BackgroundServices/
│   │   │   └── LeaseExpirationReaperService.cs
│   │   └── InfrastructureServiceCollectionExtensions.cs
│   ├── Dagforge.Contracts/        # orchestrator.proto → server + client stubs
│   ├── Dagforge.Api/              # ASP.NET Core host (REST + gRPC + SignalR)
│   │   ├── Dockerfile             # multi-stage, non-root runtime
│   │   ├── Auth/                  # Neon Auth JWT handler + EdDSA validator
│   │   ├── Contracts/             # REST request/response DTOs
│   │   ├── Mapping/               # domain ↔ transport mapping
│   │   ├── Endpoints/             # Minimal API workflow endpoints
│   │   ├── Grpc/OrchestratorGrpcService.cs
│   │   ├── Hubs/ExecutionHub.cs
│   │   ├── Realtime/ExecutionLogEvent.cs
│   │   └── wwwroot/               # built React bundle (generated by Vite)
│   └── Dagforge.Worker/           # concurrent worker console host
│       ├── Dockerfile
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

## 7. REST control plane, dashboard and Docker (Phase 4)

### 7.1 Endpoints

The REST surface is intentionally small; it reuses the same
`Result<T> → ErrorType → HTTP` mapping as the gRPC service. Every route below
requires a Managed Better Auth bearer token and is scoped to the token's
`sub` claim; another user's definition or run returns `404`.

| Method | Route | Success | Purpose |
|---|---|---|---|
| `GET` | `/api/me` | `200` | Return the signed-in user id, email and name |
| `POST` | `/api/workflows` | `201` | Validate a JSON DAG, persist it under the caller and return it |
| `GET` | `/api/workflows` | `200` | List only the caller's definitions (newest first) |
| `GET` | `/api/workflows/{id}` | `200` | Load one owned definition with jobs and resolved edges |
| `PUT` | `/api/workflows/{id}` | `200` | Replace an owned definition in place, keeping matched job ids |
| `POST` | `/api/workflows/{id}/trigger` | `201` | Create a run, snapshot retry policies and unlock root jobs |
| `GET` | `/api/workflows/{id}/runs` | `200` | Recent runs of an owned definition, newest first |
| `GET` | `/api/runs/{runId}` | `200` | Full run, per-node state, edges and aggregate counts |

Requests without a valid JWT get `401`; a valid JWT for a different owner gets
`404`, so the API never reveals that someone else's workflow exists. The
dashboard obtains the JWT from `getSession().session.token` (Managed Auth's
`set-auth-jwt` response header) and sends it as `Authorization: Bearer …`.
SignalR sends the same token through `accessTokenFactory`; `JoinRun` also
verifies that the run belongs to the caller before joining the group.

For curl, sign in once and keep the JWT in a shell variable:

```bash
AUTH="https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth"
ORIGIN="https://dagforge-web.vercel.app"
COOKIE=$(curl -sS -D - -o /dev/null -X POST "$AUTH/sign-in/email" \
  -H "Origin: $ORIGIN" -H 'Content-Type: application/json' \
  -d '{"email":"demo@dagforge.dev","password":"DagforgeDemo!2026"}' \
  | grep -i '^set-cookie' | sed -E 's/^[^:]+: //' | cut -d';' -f1 | tr -d '\r')
TOKEN=$(curl -sS -D - -o /dev/null "$AUTH/get-session" \
  -H "Origin: $ORIGIN" -H "Cookie: $COOKIE" \
  | grep -i '^set-auth-jwt' | sed -E 's/^[^:]+: //' | tr -d '\r')

curl -sS http://localhost:5050/api/workflows -H "Authorization: Bearer $TOKEN"
```

Domain errors map to transport statuses without exceptions in the application
layer:

| `ErrorType` | HTTP | Typical code |
|---|---|---|
| `Validation` | `400` | `dag.cycle`, `job.dependency.unknown`, `job.payload.invalid` |
| `NotFound` | `404` | `workflow.not-found`, `run.not-found` |
| `Conflict` | `409` | `job.task-key.duplicate`, `execution.invalid-transition` |
| `Forbidden` | `403` | reserved for worker authentication |
| `Unexpected` | `500` | corrupt or orphaned persisted state |

Create a diamond DAG (job order does not matter; edges are resolved by task
key in a second pass):

```bash
curl -sS -X POST http://localhost:5050/api/workflows \
  -H 'Content-Type: application/json' \
  -d '{
    "name": "demo-pipeline",
    "cronSchedule": null,
    "jobs": [
      { "taskKey": "build",      "commandPayload": { "type": "shell", "command": "dotnet build", "duration_seconds": 4 }, "maxRetries": 0, "timeoutSeconds": 120, "dependsOn": [] },
      { "taskKey": "lint",       "commandPayload": { "type": "shell", "command": "dotnet format", "duration_seconds": 3 }, "maxRetries": 0, "timeoutSeconds": 120, "dependsOn": ["build"] },
      { "taskKey": "unit-tests", "commandPayload": { "type": "shell", "command": "dotnet test", "duration_seconds": 6, "failure_rate": 0.2 }, "maxRetries": 2, "timeoutSeconds": 180, "dependsOn": ["build"] },
      { "taskKey": "publish",    "commandPayload": { "type": "webhook", "url": "https://hooks.example.test/dagforge", "duration_seconds": 2 }, "maxRetries": 0, "timeoutSeconds": 120, "dependsOn": ["lint", "unit-tests"] }
    ]
  }'
```

The response is the stored definition (abridged):

```json
{
  "id": "01a24021-9c16-7598-8ff6-e12183279194",
  "name": "demo-pipeline",
  "cronSchedule": null,
  "createdAt": "2026-12-04T08:20:00+00:00",
  "jobs": [
    { "id": "…", "taskKey": "build", "commandPayload": { "type": "shell", "command": "dotnet build", "duration_seconds": 4 }, "maxRetries": 0, "timeoutSeconds": 120, "dependsOn": [] },
    { "id": "…", "taskKey": "lint",  "dependsOn": ["build"], "maxRetries": 0, "timeoutSeconds": 120 },
    { "id": "…", "taskKey": "unit-tests", "dependsOn": ["build"], "maxRetries": 2, "timeoutSeconds": 180 },
    { "id": "…", "taskKey": "publish", "dependsOn": ["lint", "unit-tests"], "maxRetries": 0, "timeoutSeconds": 120 }
  ]
}
```

Trigger it and inspect the run:

```bash
WF_ID="01a24021-9c16-7598-8ff6-e12183279194"
curl -sS -X POST "http://localhost:5050/api/workflows/$WF_ID/trigger"

RUN_ID="01a24022-3b43-7ad4-ba91-6963e1d68f4a"
curl -sS "http://localhost:5050/api/runs/$RUN_ID"
```

`WorkflowRun.Create` materializes one `JobExecution` per job. The trigger then
starts the run and calls `EvaluateReadyJobs`, so root nodes are `Ready`
immediately while every dependent is `Blocked`:

```json
{
  "runId": "01a24022-3b43-7ad4-ba91-6963e1d68f4a",
  "workflowDefinitionId": "01a24021-9c16-7598-8ff6-e12183279194",
  "workflowName": "demo-pipeline",
  "status": "Running",
  "counts": { "total": 4, "blocked": 3, "ready": 1, "leased": 0, "running": 0, "succeeded": 0, "failed": 0, "skipped": 0 },
  "nodes": [
    { "executionId": "…", "taskKey": "build", "status": "Ready", "attemptCount": 0, "maxRetries": 0 },
    { "executionId": "…", "taskKey": "lint", "status": "Blocked", "attemptCount": 0, "maxRetries": 0 }
  ],
  "edges": [
    { "from": "build", "to": "lint" },
    { "from": "build", "to": "unit-tests" },
    { "from": "lint", "to": "publish" },
    { "from": "unit-tests", "to": "publish" }
  ]
}
```

An invalid graph never reaches the database. A cycle returns `400` with the
exact DFS path in `detail` and a stable `code`:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Workflow validation failed",
  "status": 400,
  "detail": "Dependency cycle detected: a -> b -> a.",
  "code": "dag.cycle"
}
```

### 7.2 Live dashboard

The dashboard is a React + Vite application in `frontend/`. Vite builds it
straight into `src/Dagforge.Api/wwwroot`, so the API serves the same bundle that
Vercel publishes:

| Piece | Purpose |
|---|---|
| `frontend/src/App.tsx` | Workspace state: catalog, editor graph, runs, polling, shortcuts |
| `frontend/src/components/TopBar.tsx` | 48px header: workflow switcher, editable title, cron badge, Editor / Run History switcher, run selector, **Save DAG**, **▶ Run** |
| `frontend/src/components/FlowCanvas.tsx` | React Flow canvas, dot grid, floating toolbar (Add Job, Auto-Layout, Fit View, Validate) |
| `frontend/src/components/DagNode.tsx` | 240px node card with status dot, task key, duration/attempt badge, command preview and worker/dependency footer |
| `frontend/src/components/Inspector.tsx` | 380px drawer: **Config** (payload, retries, timeout, dependencies) and **Logs & Execution** |
| `frontend/src/components/RunHistory.tsx` | Run table; selecting a row projects that run onto the canvas |
| `frontend/src/lib/dag.ts` | Dagre layout, graph ⇄ draft conversion, cycle detection and validation |
| `frontend/src/lib/signalr.ts` | SignalR connection with `JoinRun`/`LeaveRun` and reconnect backoff |

`frontend/src/lib/config.ts` resolves the API origin: same-origin on
`localhost` and `*.onrender.com`, and the public Render URL when the dashboard
is hosted statically on Vercel. `window.DAGFORGE_API_BASE` and
`window.DAGFORGE_AUTH_URL` override the defaults before the bundle loads.

The dashboard signs in with Managed Better Auth through `@neon/auth`. The
session JWT is attached to every REST call and to the SignalR handshake. A
`401` triggers one silent token refresh; if that fails, the app returns to the
sign-in screen.

The editor is an interactive DAG canvas:

* Drag nodes, pan/zoom, and drag between handles to add a dependency.
  `Backspace`/`Delete` removes the selected node or edge. Every mutation marks
  the draft dirty.
* **Add Job** creates a uniquely keyed node; **Auto-Layout** re-runs Dagre
  left-to-right; **Fit View** frames the graph; **Validate** checks task keys,
  payloads, retries, timeouts and cycles before the server sees them.
* Connecting an edge that would close a cycle is rejected, the offending edges
  flash red, and a toast prints the exact path (`job-a → job-b → job-a`).
* **Save DAG** persists the whole graph with `PUT /api/workflows/{id}`. Jobs are
  matched by identifier, so renaming a task key keeps its execution history.
  New nodes are sent without an id and receive one on save.
* The header run selector projects a run's statuses, durations, workers and
  retries onto the same canvas; edges animate when an upstream job succeeded
  and its child is running. The inspector's **Logs & Execution** tab shows
  `AssignedWorkerId`, `LeaseExpiresAt`, attempt counts and the streamed
  terminal, with auto-scroll and copy controls.
* `⌘S`/`Ctrl+S` saves, `⌘↵`/`Ctrl+Enter` triggers a run, and `Esc` closes the
  inspector.

`⌘S` and `⌘↵` are handled globally; the run view uses the same 2-second poll of
`GET /api/runs/{runId}` as a fallback when SignalR cannot connect, so the DAG
still advances if WebSockets are blocked.

Node classes are driven by `JobExecutionStatus`:

| State | Colour | Meaning |
|---|---|---|
| `Blocked` | slate | waiting for upstream parents |
| `Ready` | amber | every parent succeeded; waiting for a worker |
| `Leased` / `Running` | blue, pulsing | a worker owns the lease and is executing |
| `Succeeded` | emerald | terminal success |
| `Failed` | red | terminal failure; dependents will be skipped |
| `Skipped` | muted grey | upstream failure, skip or cancellation |

The first heartbeat for a leased job also acknowledges the work and moves the
execution from `Leased` to `Running`. The dashboard therefore distinguishes
"claimed" from "executing" without a dedicated start RPC; short jobs may jump
straight from `Leased` to `Succeeded` if they finish before the first heartbeat.

### 7.3 Docker Compose

`docker-compose.yml` starts three services:

| Service | Image / build | Ports | Notes |
|---|---|---|---|
| `postgres` | `postgres:17-alpine` | `5432` | named volume + `pg_isready` healthcheck |
| `orchestrator-api` | `src/Dagforge.Api/Dockerfile` | `5050`, `5051` | REST/UI on 5050, gRPC on 5051, migrations on startup |
| `orchestrator-worker` | `src/Dagforge.Worker/Dockerfile` | none | `deploy.replicas: 3`, connects to `http://orchestrator-api:5051` |

```bash
docker compose up --build          # build + start all services
docker compose ps                  # one API, three workers
docker compose logs -f orchestrator-api
docker compose down                # keep the database volume
docker compose down -v             # also remove workflow data
```

The API reads `DAGFORGE_CONNECTION` (a key/value string in Compose) and
`DAGFORGE_AUTO_MIGRATE=true`. The worker reads the standard `Worker__*`
overrides. Compose exposes both API ports, so the dashboard and `grpcurl` work
from the host:

```bash
grpcurl -plaintext localhost:5051 list
grpcurl -plaintext localhost:5051 dagforge.orchestrator.v1.OrchestratorService/RequestWork \
  -d '{"workerId":"manual","leaseSeconds":60}'
```

Both Dockerfiles are multi-stage: the SDK image restores and publishes, and
the runtime image contains only the published output and runs as the non-root
`APP_UID` user. The API image uses `aspnet:9.0`; the worker uses
`runtime:9.0` because it has no HTTP server of its own.

> The worker still **simulates** shell commands and webhooks. Docker packages
> the orchestration protocol, not an arbitrary code execution sandbox.

### 7.4 Production: Vercel + Render + Neon

The shipped demo splits the system across three managed pieces:

| Piece | Host | What runs |
|---|---|---|
| Dashboard | Vercel static site | React bundle built from `frontend/` into `src/Dagforge.Api/wwwroot` |
| Control plane + worker | Render Docker web service, Singapore | `Dagforge.Api` on `$PORT`, gRPC on `5051`, one `Dagforge.Worker` |
| PostgreSQL + Auth | Neon, `ap-southeast-2` | the `dagforge` database and its `neon_auth` schema |

Live deployment:

* Dashboard: <https://dagforge-web.vercel.app>
* API + worker: <https://dagforge-control-plane.onrender.com>
* Render service: <https://dashboard.render.com/web/srv-dc98go8m7kps73fng96g>

`deploy/render/Dockerfile` publishes both projects into one image and
`deploy/render/run.sh` supervises the API and worker processes. The API listens
on Render's `$PORT` (the `PORT` override in `Program.cs` rewrites the Kestrel
endpoint) and keeps gRPC on `127.0.0.1:5051`; the worker reaches it over
loopback, so the free web plan hosts the whole control plane. `render.yaml` is
the matching Blueprint and prompts for `DAGFORGE_CONNECTION`.

Neon Auth is already enabled on the `dagforge` database. The API needs only
one auth setting:

```text
NEON_AUTH_BASE_URL=https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth
```

The issuer and audience are derived from that URL's origin and the JWKS is
fetched from `<base>/.well-known/jwks.json`. If the variable is missing, the
API fails closed: `/api` and `/hubs` return `401`, while `/health` and the
dashboard bundle stay reachable.

Deploy order:

1. Push the repository and create the Blueprint from `render.yaml`. Paste the
   Neon connection string when Render prompts for `DAGFORGE_CONNECTION`; the
   API applies pending EF migrations during startup.
2. Wait for `https://<service>.onrender.com/health` to return
   `{"status":"ok","database":"reachable"}`.
3. Deploy the dashboard:

   ```bash
   vercel link --yes --project dagforge-web
   vercel deploy --prod --yes
   ```

   `vercel.json` installs and builds `frontend/`, then publishes
   `src/Dagforge.Api/wwwroot`. The Render image runs the same build in a Node
   stage, so both hosts ship the same UI.
4. Seed the demo accounts and workflows once:

   ```bash
   node deploy/seed/seed-demo.mjs
   ```

   The script signs up (or signs in) the demo users, obtains a JWT through
   `set-auth-jwt`, creates any missing workflows and triggers one run per
   workflow. It is idempotent and prints the demo logins at the end.
5. Open the Vercel URL, sign in as `demo@dagforge.dev` /
   `DagforgeDemo!2026`, pick a workflow in the header switcher, and press
   **▶ Run**. SignalR connects directly to Render (CORS allows the bearer
   token), and the 2-second poll remains the fallback when WebSockets are
   blocked.

The free Render web service sleeps after idle traffic, and a suspended Neon
branch wakes on the first query, so the first request after a pause can take a
few seconds. Database migrations only run in the API process; the worker waits
for the gRPC port, which Kestrel binds after migrations finish.

---

## 8. Test coverage (82 Phase 1 + 21 Phase 2 + 43 Phase 3/4/5 tests)

`dotnet test` result (no database required):

```
Passed! - Failed: 0, Passed: 136, Skipped: 10, Total: 146
```

With `DAGFORGE_TEST_DB` pointing at a disposable PostgreSQL database, all ten
database facts also run:

```
Passed! - Failed: 0, Passed: 146, Skipped: 0, Total: 146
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
| REST definitions | create validates the DAG before persisting, returns the stored definition, rejects cycles with `dag.cycle` and an exact path |
| REST triggers | a trigger materializes one execution per job, roots become `Ready`, dependents `Blocked`, retry policy is snapshotted |
| REST runs | run graph exposes per-node state, attempt counts, aggregate counts and edges; unknown ids return `404` |
| Worker simulation | legacy payload defaults, explicit duration/failure rate, malformed JSON fallback, clamping, failure threshold |
| Worker options | heartbeat must be shorter than the lease, positive concurrency, non-blank orchestrator address |

Test-only rehydration (`JobDefinition.Rehydrate`, `WorkflowDefinition.Rehydrate`)
is `internal` and exposed through `InternalsVisibleTo("Dagforge.Tests")`.
It exists so tests can simulate corrupt persisted graphs that the definition-time
guards would otherwise prevent — the validator must still catch them.

---

## 9. Build & run

```bash
export PATH="$HOME/.dotnet:$PATH"
cd dagforge

dotnet build Dagforge.sln -c Release
dotnet test  Dagforge.sln -c Release   # 133 run, 10 skipped without a database
```

Both complete with **0 warnings, 0 errors** (nullable warnings are promoted to
errors via `Directory.Build.props`); `dotnet format --verify-no-changes` is
clean.

### 9.1 Database: Neon (or local PostgreSQL)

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

Managed Better Auth is enabled on the Neon branch. Point the API at it with:

```bash
export NEON_AUTH_BASE_URL="https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth"
```

Without it, `/api` and `/hubs` return `401` (fail closed); `/health` and the
dashboard bundle remain reachable. The auth issuer and audience are the URL
origin, and the EdDSA signing key is read from
`<base>/.well-known/jwks.json`.

### 9.2 Run the control plane and a worker

Build the dashboard once so the API can serve it (or run `npm run dev` inside
`frontend/` for hot reload against `localhost:5050`):

```bash
cd frontend && npm ci && npm run build && cd ..
```

```bash
# terminal 1 — REST + dashboard on :5050, gRPC on :5051
export NEON_AUTH_BASE_URL="https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth"
dotnet run --project src/Dagforge.Api

# terminal 2 — seed demo accounts, workflows and first runs
DAGFORGE_API_BASE=http://localhost:5050 \
DAGFORGE_ORIGIN=http://localhost:5050 \
node deploy/seed/seed-demo.mjs

# terminal 3 — concurrent worker (simulated tasks)
dotnet run --project src/Dagforge.Worker
```

The API exposes:

* `http://localhost:5050/` — the dashboard. Sign in with
  `demo@dagforge.dev` / `DagforgeDemo!2026`, pick a workflow in the header
  switcher, then press **▶ Run**.
* `GET http://localhost:5050/health` — process + database reachability.
* `http://localhost:5050/api/workflows`, `/api/workflows/{id}/runs` and
  `/api/runs/{runId}` — authenticated REST control plane (section 7.1).
* `http://localhost:5050/hubs/executions` — authenticated SignalR hub; call
  `JoinRun(runId)` to receive `ExecutionLog` and `JobCompleted` events for one
  run.
* gRPC reflection on `:5051` (for example `grpcurl -plaintext localhost:5051 list`).

The API applies pending EF migrations on startup unless
`DAGFORGE_AUTO_MIGRATE=false` is set, so a fresh database needs no manual
`dotnet ef database update` for a local run.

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

### 9.3 Integration tests

The PostgreSQL tests truncate every table, so point them at a **disposable**
database — the safest option is a separate Neon branch:

```bash
neon branches create --name test
export DAGFORGE_TEST_DB="postgresql://user:password@ep-yyyy-pooler.c-2.<region>.aws.neon.tech/dagforge?sslmode=require&channel_binding=require"
dotnet test Dagforge.sln           # 143 run, 0 skipped
```

Without the variable the ten database facts are reported as skipped, which
keeps the default suite dependency-free.

---

## 10. Next phase

1. Cron scheduling: a hosted scheduler that turns due `CronSchedule` values into
   runs exactly once, even with several API replicas.
2. `POST /api/runs/{runId}/cancel`: revoke leases, skip in-flight executions and
   let workers observe cancellation at the next heartbeat.
3. Worker authentication (mTLS or signed worker tokens) and an opt-in real
   shell runner behind a sandbox, keeping simulation the default.
4. Observability and retention: OpenTelemetry traces/metrics, per-run log
   pagination, and a configurable retention window.
