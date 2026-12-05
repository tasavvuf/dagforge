#!/usr/bin/env node
/**
 * Seeds demo accounts and workflows in a Dagforge deployment.
 *
 * Usage:
 *   node deploy/seed/seed-demo.mjs
 *
 * Environment overrides:
 *   DAGFORGE_API_BASE   default https://dagforge-control-plane.onrender.com
 *   DAGFORGE_AUTH_URL   default the dagforge Neon Auth branch URL
 *   DAGFORGE_ORIGIN     default https://dagforge-web.vercel.app
 *   SEED_RUNS           set to 0 to skip triggering a first run
 *
 * The script is idempotent: it signs in existing demo users and skips
 * workflows whose names already exist. It never prints session tokens.
 */

const API_BASE = (process.env.DAGFORGE_API_BASE || "https://dagforge-control-plane.onrender.com").replace(/\/+$/, "");
const AUTH_URL = (process.env.DAGFORGE_AUTH_URL || "https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth").replace(/\/+$/, "");
const ORIGIN = process.env.DAGFORGE_ORIGIN || "https://dagforge-web.vercel.app";
const SEED_RUNS = process.env.SEED_RUNS !== "0";

const USERS = [
  {
    email: "demo@dagforge.dev",
    password: "DagforgeDemo!2026",
    name: "Dagforge Demo",
    workflows: [
      {
        name: "release-pipeline",
        cronSchedule: null,
        jobs: [
          {
            taskKey: "build",
            commandPayload: { type: "shell", command: "dotnet build -c Release", duration_seconds: 3 },
            maxRetries: 0,
            timeoutSeconds: 120,
            dependsOn: [],
          },
          {
            taskKey: "lint",
            commandPayload: { type: "shell", command: "dotnet format --verify-no-changes", duration_seconds: 2 },
            maxRetries: 0,
            timeoutSeconds: 120,
            dependsOn: ["build"],
          },
          {
            taskKey: "unit-tests",
            commandPayload: { type: "shell", command: "dotnet test", duration_seconds: 5, failure_rate: 0.1 },
            maxRetries: 2,
            timeoutSeconds: 180,
            dependsOn: ["build"],
          },
          {
            taskKey: "publish",
            commandPayload: { type: "webhook", url: "https://hooks.example.test/dagforge", duration_seconds: 2 },
            maxRetries: 0,
            timeoutSeconds: 120,
            dependsOn: ["lint", "unit-tests"],
          },
        ],
      },
      {
        name: "nightly-etl",
        cronSchedule: "0 2 * * *",
        jobs: [
          {
            taskKey: "extract",
            commandPayload: { type: "shell", command: "python jobs/extract.py --date today", duration_seconds: 3 },
            maxRetries: 1,
            timeoutSeconds: 300,
            dependsOn: [],
          },
          {
            taskKey: "transform",
            commandPayload: { type: "shell", command: "python jobs/transform.py --dedupe", duration_seconds: 4 },
            maxRetries: 1,
            timeoutSeconds: 300,
            dependsOn: ["extract"],
          },
          {
            taskKey: "load",
            commandPayload: { type: "webhook", url: "https://warehouse.example.test/load", duration_seconds: 3 },
            maxRetries: 0,
            timeoutSeconds: 300,
            dependsOn: ["transform"],
          },
          {
            taskKey: "report",
            commandPayload: { type: "shell", command: "python jobs/report.py --email ops@example.test", duration_seconds: 2 },
            maxRetries: 0,
            timeoutSeconds: 120,
            dependsOn: ["load"],
          },
        ],
      },
      {
        name: "fanout-merge",
        cronSchedule: null,
        jobs: [
          {
            taskKey: "split",
            commandPayload: { type: "shell", command: "python jobs/split.py --shards 3", duration_seconds: 2 },
            maxRetries: 0,
            timeoutSeconds: 120,
            dependsOn: [],
          },
          {
            taskKey: "worker-a",
            commandPayload: { type: "shell", command: "python jobs/shard.py --shard a", duration_seconds: 4 },
            maxRetries: 1,
            timeoutSeconds: 180,
            dependsOn: ["split"],
          },
          {
            taskKey: "worker-b",
            commandPayload: { type: "shell", command: "python jobs/shard.py --shard b", duration_seconds: 4 },
            maxRetries: 1,
            timeoutSeconds: 180,
            dependsOn: ["split"],
          },
          {
            taskKey: "worker-c",
            commandPayload: { type: "shell", command: "python jobs/shard.py --shard c", duration_seconds: 4 },
            maxRetries: 1,
            timeoutSeconds: 180,
            dependsOn: ["split"],
          },
          {
            taskKey: "merge",
            commandPayload: { type: "shell", command: "python jobs/merge.py --verify", duration_seconds: 3 },
            maxRetries: 0,
            timeoutSeconds: 180,
            dependsOn: ["worker-a", "worker-b", "worker-c"],
          },
        ],
      },
    ],
  },
  {
    email: "operator@dagforge.dev",
    password: "DagforgeOperator!2026",
    name: "Dagforge Operator",
    workflows: [
      {
        name: "ops-healthcheck",
        cronSchedule: "*/15 * * * *",
        jobs: [
          {
            taskKey: "api-health",
            commandPayload: { type: "webhook", url: "https://api.example.test/health", duration_seconds: 2 },
            maxRetries: 1,
            timeoutSeconds: 60,
            dependsOn: [],
          },
          {
            taskKey: "db-health",
            commandPayload: { type: "shell", command: "pg_isready -h db.internal", duration_seconds: 2 },
            maxRetries: 1,
            timeoutSeconds: 60,
            dependsOn: [],
          },
          {
            taskKey: "cache-health",
            commandPayload: { type: "shell", command: "redis-cli ping", duration_seconds: 1 },
            maxRetries: 1,
            timeoutSeconds: 60,
            dependsOn: [],
          },
          {
            taskKey: "summary",
            commandPayload: { type: "shell", command: "python jobs/health-summary.py", duration_seconds: 2 },
            maxRetries: 0,
            timeoutSeconds: 60,
            dependsOn: ["api-health", "db-health", "cache-health"],
          },
        ],
      },
    ],
  },
];

function log(message) {
  process.stdout.write(`${message}\n`);
}

async function readJson(response) {
  const text = await response.text();
  if (!text) return null;
  try {
    return JSON.parse(text);
  } catch {
    return { title: text };
  }
}

async function authRequest(path, body) {
  const response = await fetch(`${AUTH_URL}${path}`, {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      Origin: ORIGIN,
    },
    body: JSON.stringify(body),
  });

  const data = await readJson(response);
  return { response, data };
}

function readCookie(response) {
  const values = typeof response.headers.getSetCookie === "function"
    ? response.headers.getSetCookie()
    : [];

  const cookie = values.find(value => /session_token=/.test(value));
  if (!cookie) return null;
  return cookie.split(";")[0];
}

async function jwtForUser(user) {
  let result = await authRequest("/sign-up/email", {
    email: user.email,
    password: user.password,
    name: user.name,
  });

  let cookie = readCookie(result.response);

  if (!result.response.ok) {
    const code = String(result.data?.code || "");
    const message = String(result.data?.message || "");
    if (!/EXIST/i.test(code) && !/already exists/i.test(message)) {
      throw new Error(`Sign-up failed for ${user.email}: ${message || result.response.status}`);
    }

    result = await authRequest("/sign-in/email", {
      email: user.email,
      password: user.password,
    });

    if (!result.response.ok) {
      throw new Error(`Sign-in failed for ${user.email}: ${result.data?.message || result.response.status}`);
    }

    cookie = readCookie(result.response);
  }

  if (!cookie) {
    throw new Error(`The auth service did not return a session cookie for ${user.email}.`);
  }

  const sessionResponse = await fetch(`${AUTH_URL}/get-session`, {
    headers: {
      Origin: ORIGIN,
      Cookie: cookie,
    },
  });

  if (!sessionResponse.ok) {
    throw new Error(`Session lookup failed for ${user.email}: HTTP ${sessionResponse.status}`);
  }

  const jwt = sessionResponse.headers.get("set-auth-jwt");
  if (!jwt) {
    throw new Error(`The auth service did not return a JWT for ${user.email}.`);
  }

  return jwt;
}

async function api(jwt, path, options = {}) {
  const response = await fetch(`${API_BASE}${path}`, {
    ...options,
    headers: {
      ...(options.body ? { "Content-Type": "application/json" } : {}),
      ...(options.headers || {}),
      Authorization: `Bearer ${jwt}`,
    },
  });

  const data = await readJson(response);
  if (!response.ok) {
    throw new Error(`${options.method || "GET"} ${path} failed: HTTP ${response.status} ${data?.detail || data?.title || ""}`.trim());
  }

  return data;
}

async function seedUser(user) {
  log(`\n→ ${user.email}`);
  const jwt = await jwtForUser(user);
  log("  authenticated");

  const existing = await api(jwt, "/api/workflows");
  const byName = new Map(existing.map(workflow => [workflow.name, workflow]));
  let created = 0;

  for (const definition of user.workflows) {
    if (byName.has(definition.name)) {
      log(`  = ${definition.name} already exists`);
      continue;
    }

    const workflow = await api(jwt, "/api/workflows", {
      method: "POST",
      body: JSON.stringify(definition),
    });

    byName.set(workflow.name, workflow);
    created += 1;
    log(`  + ${definition.name} (${workflow.jobs.length} jobs)`);
  }

  if (!SEED_RUNS) {
    log("  · skipped first runs (SEED_RUNS=0)");
    return { created, skipped: user.workflows.length - created };
  }

  let triggered = 0;
  for (const definition of user.workflows) {
    const workflow = byName.get(definition.name);
    if (!workflow) continue;

    const runs = await api(jwt, `/api/workflows/${workflow.id}/runs`);
    if (runs.length > 0) {
      log(`  = ${definition.name} already has ${runs.length} run(s)`);
      continue;
    }

    const run = await api(jwt, `/api/workflows/${workflow.id}/trigger`, { method: "POST" });
    triggered += 1;
    log(`  ▶ ${definition.name} run ${run.runId}`);
  }

  return { created, skipped: user.workflows.length - created, triggered };
}

async function main() {
  log(`Dagforge seed`);
  log(`  API:    ${API_BASE}`);
  log(`  Auth:   ${AUTH_URL}`);
  log(`  Origin: ${ORIGIN}`);

  let totalCreated = 0;
  for (const user of USERS) {
    const result = await seedUser(user);
    totalCreated += result.created;
  }

  log(`\nDone. ${totalCreated} workflow(s) created.`);
  log(`\nDemo logins`);
  for (const user of USERS) {
    log(`  ${user.email}  ${user.password}`);
  }
}

main().catch(error => {
  console.error(`\nSeed failed: ${error.message}`);
  process.exitCode = 1;
});
