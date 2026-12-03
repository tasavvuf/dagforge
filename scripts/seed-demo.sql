-- Dagforge demo data: a diamond DAG with one flaky job.
--
--   build ─┬─> lint ────────┬─> publish
--          └─> unit-tests ──┘
--
-- Run it against a disposable database:
--   psql "$DATABASE_URL" -f scripts/seed-demo.sql
--
-- WARNING: truncates all Dagforge tables first.

TRUNCATE TABLE job_executions, job_definitions, workflow_runs, workflow_definitions CASCADE;

INSERT INTO workflow_definitions (id, name, cron_schedule, created_at)
VALUES (
  '018f0000-0000-7000-8000-000000000001',
  'demo-pipeline',
  NULL,
  now()
);

INSERT INTO job_definitions
  (id, workflow_definition_id, task_key, command_payload, max_retries, timeout_seconds, dependency_ids)
VALUES
  (
    '018f0000-0000-7000-8000-000000000101',
    '018f0000-0000-7000-8000-000000000001',
    'build',
    '{"type":"shell","command":"dotnet build","duration_seconds":4}',
    0,
    120,
    '{}'
  ),
  (
    '018f0000-0000-7000-8000-000000000102',
    '018f0000-0000-7000-8000-000000000001',
    'lint',
    '{"type":"shell","command":"dotnet format --verify-no-changes","duration_seconds":3}',
    0,
    120,
    '{018f0000-0000-7000-8000-000000000101}'
  ),
  (
    '018f0000-0000-7000-8000-000000000103',
    '018f0000-0000-7000-8000-000000000001',
    'unit-tests',
    '{"type":"shell","command":"dotnet test","duration_seconds":6,"failure_rate":0.2}',
    1,
    180,
    '{018f0000-0000-7000-8000-000000000101}'
  ),
  (
    '018f0000-0000-7000-8000-000000000104',
    '018f0000-0000-7000-8000-000000000001',
    'publish',
    '{"type":"webhook","url":"https://hooks.example.test/dagforge","duration_seconds":2}',
    0,
    120,
    '{018f0000-0000-7000-8000-000000000102,018f0000-0000-7000-8000-000000000103}'
  );

INSERT INTO workflow_runs
  (id, workflow_definition_id, status, created_at, started_at, completed_at)
VALUES (
  '018f0000-0000-7000-8000-000000000201',
  '018f0000-0000-7000-8000-000000000001',
  'Running',
  now(),
  now(),
  NULL
);

INSERT INTO job_executions
  (id, workflow_run_id, job_definition_id, status, attempt_count, max_retries,
   assigned_worker_id, lease_expires_at, logs, last_error, created_at, started_at, completed_at)
VALUES
  (
    '018f0000-0000-7000-8000-000000000301',
    '018f0000-0000-7000-8000-000000000201',
    '018f0000-0000-7000-8000-000000000101',
    'Ready', 0, 0, NULL, NULL, NULL, NULL, now(), NULL, NULL
  ),
  (
    '018f0000-0000-7000-8000-000000000302',
    '018f0000-0000-7000-8000-000000000201',
    '018f0000-0000-7000-8000-000000000102',
    'Blocked', 0, 0, NULL, NULL, NULL, NULL, now(), NULL, NULL
  ),
  (
    '018f0000-0000-7000-8000-000000000303',
    '018f0000-0000-7000-8000-000000000201',
    '018f0000-0000-7000-8000-000000000103',
    'Blocked', 0, 1, NULL, NULL, NULL, NULL, now(), NULL, NULL
  ),
  (
    '018f0000-0000-7000-8000-000000000304',
    '018f0000-0000-7000-8000-000000000201',
    '018f0000-0000-7000-8000-000000000104',
    'Blocked', 0, 0, NULL, NULL, NULL, NULL, now(), NULL, NULL
  );
