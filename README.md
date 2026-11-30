# Dagforge — Dependency Graph & Distributed Task Orchestrator

**Repository:** <https://github.com/tasavvuf/dagforge>

A self-hosted, lightweight Airflow / GitHub Actions engine built with **.NET 9**.
Dagforge turns a declarative job graph into a lease-based, retry-aware execution
plan and exposes the same domain engine to a REST API, a gRPC worker fleet, and
real-time log consumers.

> **Status: Phase 1 complete.**
> Domain model, DAG algorithms, execution planner, and tests are implemented.
> gRPC, the Worker node, SignalR, EF Core persistence, and the REST API are
> intentionally deferred to Phase 2.

---

## 1. Solution layout

```
dagforge/
├── Dagforge.sln
├── Directory.Build.props          # strict nullable, net9.0, XML docs
├── global.json                    # SDK pin (9.0.100+, latest feature band)
├── .editorconfig
├── src/
│   ├── Dagforge.Domain/       # zero NuGet dependencies
│   │   ├── Primitives/
│   │   │   ├── Error.cs           # ErrorType + immutable Error record
│   │   │   └── Result.cs          # Result / Result<T> (no control-flow throws)
│   │   └── Workflows/
│   │       ├── WorkflowDefinition.cs
│   │       ├── JobDefinition.cs
│   │       ├── WorkflowRun.cs
│   │       ├── JobExecution.cs    # lease + retry state machine
│   │       ├── WorkflowStatuses.cs
│   │       └── DomainErrors.cs
│   ├── Dagforge.Application/
│   │   ├── Dag/
│   │   │   ├── IDagValidationService.cs
│   │   │   ├── DagValidationService.cs   # Kahn + 3-colour DFS
│   │   │   ├── DagValidationReport.cs
│   │   │   └── DagErrors.cs
│   │   └── Execution/
│   │       ├── IWorkflowExecutionPlanner.cs
│   │       ├── WorkflowExecutionPlanner.cs # EvaluateReadyJobs
│   │       └── ExecutionEvaluation.cs
│   └── Dagforge.Infrastructure/  # reserved for EF Core 9 / Npgsql (Phase 2)
└── tests/
    └── Dagforge.Tests/           # xUnit + FluentAssertions 6.12.2
        ├── Application/
        ├── Domain/
        └── Support/
```

Phase 2 adds `src/Dagforge.Api`, `src/Dagforge.Worker`, and
`src/Dagforge.Contracts`.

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

### 2.3 Phase 2 commands (deferred — do not run yet)

```bash
dotnet new webapi  -n Dagforge.Api     -o src/Dagforge.Api     -f net9.0 --use-controllers
dotnet new worker  -n Dagforge.Worker  -o src/Dagforge.Worker  -f net9.0
dotnet new classlib -n Dagforge.Contracts -o src/Dagforge.Contracts -f net9.0

dotnet sln add src/Dagforge.Api src/Dagforge.Worker src/Dagforge.Contracts

dotnet add src/Dagforge.Api reference src/Dagforge.Application src/Dagforge.Infrastructure src/Dagforge.Contracts
dotnet add src/Dagforge.Worker reference src/Dagforge.Contracts

# Persistence + transport (Phase 2)
dotnet add src/Dagforge.Infrastructure package Npgsql.EntityFrameworkCore.PostgreSQL --version 9.*
dotnet add src/Dagforge.Infrastructure package Microsoft.EntityFrameworkCore.Design --version 9.*
dotnet add src/Dagforge.Api package Grpc.AspNetCore --version 2.*
dotnet add src/Dagforge.Worker package Grpc.Net.Client --version 2.*
dotnet add src/Dagforge.Contracts package Grpc.Tools --version 2.*
```

`Dagforge.Contracts` is a proto-only project; its `.csproj` will carry
`<Protobuf Include="Protos/**/*.proto" GrpcServices="Both" />`.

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

## 5. Test coverage (74 tests)

`dotnet test` result:

```
Passed! - Failed: 0, Passed: 74, Skipped: 0, Total: 74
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

Test-only rehydration (`JobDefinition.Rehydrate`, `WorkflowDefinition.Rehydrate`)
is `internal` and exposed through `InternalsVisibleTo("Dagforge.Tests")`.
It exists so tests can simulate corrupt persisted graphs that the definition-time
guards would otherwise prevent — the validator must still catch them.

---

## 6. Build & run

```bash
export PATH="$HOME/.dotnet:$PATH"
cd dagforge

dotnet build Dagforge.sln
dotnet test  Dagforge.sln
```

Both complete with **0 warnings, 0 errors** (nullable warnings are promoted to
errors via `Directory.Build.props`).

---

## 7. Next phase

1. EF Core 9 + Npgsql mappings (owned collections for `DependencyIds`,
   `Executions`, UTC converters, optimistic concurrency on `JobExecution`).
2. Initial migration and repository implementations.
3. `Dagforge.Contracts` protos + gRPC server/client.
4. Worker node with lease renewal and log streaming.
5. SignalR hub, REST endpoints, and a lease-expiry sweeper that calls
   `RequeueIfLeaseExpired` and then `EvaluateReadyJobs`.
