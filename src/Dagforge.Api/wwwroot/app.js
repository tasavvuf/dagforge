/* Dagforge dashboard.
 *
 * A dependency-free ES module that talks to:
 *   - Managed Better Auth (Neon Auth) for sign-in and short-lived JWTs
 *   - the Dagforge REST API for workflows, runs and history
 *   - the SignalR hub for live worker output
 *
 * Auth and Mermaid are loaded as ES modules from jsDelivr, the same CDN the
 * previous dashboard used. SignalR is a classic script loaded by index.html.
 */

const API_BASE = String(window.DAGFORGE_API_BASE || "").replace(/\/+$/, "");
const AUTH_URL = String(window.DAGFORGE_AUTH_URL || "").replace(/\/+$/, "");
const apiUrl = path => `${API_BASE}${path}`;

const DEMO = {
  email: "demo@dagforge.dev",
  password: "DagforgeDemo!2026",
  name: "Dagforge Demo",
};

const TERMINAL = new Set(["Succeeded", "Failed", "Cancelled"]);
const STORAGE = {
  workflowId: "dagforge.workflowId",
  runId: "dagforge.runId",
};

const TEMPLATES = {
  release: {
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
        commandPayload: { type: "shell", command: "dotnet test", duration_seconds: 5, failure_rate: 0.15 },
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
  etl: {
    name: "nightly-etl",
    cronSchedule: "0 2 * * *",
    jobs: [
      {
        taskKey: "extract",
        commandPayload: { type: "shell", command: "python jobs/extract.py", duration_seconds: 4 },
        maxRetries: 1,
        timeoutSeconds: 300,
        dependsOn: [],
      },
      {
        taskKey: "transform",
        commandPayload: { type: "shell", command: "python jobs/transform.py", duration_seconds: 6 },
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
        commandPayload: { type: "shell", command: "python jobs/report.py", duration_seconds: 2 },
        maxRetries: 0,
        timeoutSeconds: 120,
        dependsOn: ["load"],
      },
    ],
  },
  fanout: {
    name: "fanout-merge",
    cronSchedule: null,
    jobs: [
      {
        taskKey: "split",
        commandPayload: { type: "shell", command: "python jobs/split.py", duration_seconds: 2 },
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
        commandPayload: { type: "shell", command: "python jobs/merge.py", duration_seconds: 3 },
        maxRetries: 0,
        timeoutSeconds: 180,
        dependsOn: ["worker-a", "worker-b", "worker-c"],
      },
    ],
  },
};

const state = {
  authClient: null,
  mermaid: null,
  user: null,
  session: null,
  token: null,
  tokenExpiresAt: 0,
  authMode: "signin",
  workflows: [],
  selectedId: null,
  definition: null,
  runs: [],
  activeRun: null,
  activeRunSignature: "",
  view: "empty",
  selectionSeq: 0,
  runSeq: 0,
  connection: null,
  connectionState: "offline",
  joinedRunId: null,
  runPollTimer: null,
  hubRetryTimer: null,
  refreshTimer: null,
  builderTimer: null,
  logLines: [],
  logsRunId: null,
  logAutoscroll: true,
};

const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => Array.from(root.querySelectorAll(selector));

const els = {
  authScreen: $("#auth-screen"),
  app: $("#app"),
  authForm: $("#auth-form"),
  authError: $("#auth-error"),
  authSubmit: $("#auth-submit"),
  authName: $("#auth-name"),
  authEmail: $("#auth-email"),
  authPassword: $("#auth-password"),
  demoLogin: $("#demo-login"),

  connectionBadge: $("#connection-badge"),
  connectionText: $("#connection-text"),
  userName: $("#user-name"),
  userEmail: $("#user-email"),
  userAvatar: $("#user-avatar"),
  signoutBtn: $("#signout-btn"),
  menuBtn: $("#menu-btn"),
  sidebar: $("#sidebar"),
  brandLink: $("#brand-link"),

  workflowCount: $("#workflow-count"),
  workflowSearch: $("#workflow-search"),
  workflowList: $("#workflow-list"),
  newWorkflowBtn: $("#new-workflow-btn"),
  emptyNewBtn: $("#empty-new-btn"),

  overview: $("#view-overview"),
  builder: $("#view-builder"),
  runView: $("#view-run"),
  emptyView: $("#view-empty"),

  overviewCrumb: $("#overview-crumb"),
  overviewTitle: $("#overview-title"),
  overviewSubtitle: $("#overview-subtitle"),
  overviewLastStatus: $("#overview-last-status"),
  overviewMeta: $("#overview-meta"),
  overviewCron: $("#overview-cron"),
  overviewDiagram: $("#overview-diagram"),
  statJobs: $("#stat-jobs"),
  statRuns: $("#stat-runs"),
  statSucceeded: $("#stat-succeeded"),
  statFailed: $("#stat-failed"),
  jobsBody: $("#jobs-body"),
  jobsCaption: $("#jobs-caption"),
  runsList: $("#runs-list"),
  runBtn: $("#run-btn"),
  duplicateBtn: $("#duplicate-btn"),
  refreshRunsBtn: $("#refresh-runs-btn"),

  builderName: $("#builder-name"),
  builderCron: $("#builder-cron"),
  builderJson: $("#builder-json"),
  builderValidation: $("#builder-validation"),
  builderJobCount: $("#builder-job-count"),
  builderDiagram: $("#builder-diagram"),
  builderNotes: $("#builder-notes"),
  createBtn: $("#create-btn"),
  builderCancel: $("#builder-cancel"),
  templateRow: $("#template-row"),

  runTitle: $("#run-title"),
  runId: $("#run-id"),
  runStatus: $("#run-status"),
  runCounts: $("#run-counts"),
  runTimes: $("#run-times"),
  runDiagram: $("#run-diagram"),
  logBody: $("#log-body"),
  logBadge: $("#log-run-badge"),
  logPanel: $("#log-panel"),
  logAutoscroll: $("#log-autoscroll"),
  logDownloadBtn: $("#log-download-btn"),
  logClearBtn: $("#log-clear-btn"),
  logToggleBtn: $("#log-toggle-btn"),
  runAgainBtn: $("#run-again-btn"),
  copyRunBtn: $("#copy-run-btn"),
  runBackWorkflow: $("#run-back-workflow"),

  toastStack: $("#toast-stack"),
};

class ApiError extends Error {
  constructor(message, status, body) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.body = body;
  }
}

/* ------------------------------------------------------------------ boot */

async function boot() {
  wireEvents();
  setAuthBusy(false);

  if (!AUTH_URL) {
    showAuthError("DAGFORGE_AUTH_URL is not configured. Check wwwroot/config.js.");
    return;
  }

  const [authModule, mermaidModule] = await Promise.allSettled([
    import("https://cdn.jsdelivr.net/npm/@neon/auth@0.8.2/+esm"),
    import("https://cdn.jsdelivr.net/npm/mermaid@11/dist/mermaid.esm.min.mjs"),
  ]);

  if (authModule.status === "fulfilled") {
    state.authClient = authModule.value.createAuthClient(AUTH_URL);
  } else {
    showAuthError("The sign-in library could not be loaded. Check the browser console and network access to jsDelivr.");
    console.error(authModule.reason);
    return;
  }

  if (mermaidModule.status === "fulfilled") {
    state.mermaid = mermaidModule.value.default ?? mermaidModule.value;
    configureMermaid();
  } else {
    console.warn("Mermaid could not be loaded; diagrams will show a fallback.", mermaidModule.reason);
  }

  try {
    const result = await state.authClient.getSession();
    if (result?.data?.session) {
      try {
        await enterApp(result);
        return;
      } catch (error) {
        console.error("Could not enter the app.", error);
        showLogin();
        showAuthError(error.message || "The dashboard could not load your workspace.");
        return;
      }
    }
  } catch (error) {
    console.warn("Session lookup failed.", error);
  }

  showLogin();
}

function configureMermaid() {
  state.mermaid.initialize({
    startOnLoad: false,
    theme: "dark",
    securityLevel: "loose",
    flowchart: { curve: "basis", htmlLabels: true, useMaxWidth: true },
    themeVariables: {
      background: "#0c121c",
      primaryColor: "#16202f",
      primaryTextColor: "#e8eef8",
      primaryBorderColor: "#3b4d6b",
      lineColor: "#405472",
      secondaryColor: "#121a28",
      tertiaryColor: "#0f1521",
      fontFamily: "ui-sans-serif, system-ui, sans-serif",
      fontSize: "13px",
    },
  });
}

/* ------------------------------------------------------------------ auth */

function showLogin() {
  state.user = null;
  state.session = null;
  state.token = null;
  state.tokenExpiresAt = 0;
  disconnectHub();
  els.app.hidden = true;
  els.authScreen.hidden = false;
  els.authPassword.value = "";
  setAuthBusy(false);
  setTimeout(() => els.authEmail.focus(), 50);
}

async function enterApp(sessionResult) {
  const session = sessionResult?.data?.session;
  const user = sessionResult?.data?.user;
  if (!session || !user) {
    throw new Error("The auth service returned no session.");
  }

  state.session = session;
  state.user = user;
  let token = session.token || null;
  if (!token || token.split(".").length !== 3) {
    token = await state.authClient.getJWTToken?.() ?? null;
  }
  state.token = token;
  state.tokenExpiresAt = tokenExpiry(token) ?? Date.now() + 5 * 60 * 1000;

  els.authScreen.hidden = true;
  els.app.hidden = false;
  renderUserChip();

  await loadWorkflows();

  const remembered = localStorage.getItem(STORAGE.workflowId);
  const target = state.workflows.find(item => item.id === remembered)?.id ?? state.workflows[0]?.id;
  if (target) {
    await selectWorkflow(target);
  } else {
    showView("empty");
  }

  connectHub();
}

async function handleAuthSubmit(event) {
  event.preventDefault();
  showAuthError(null);
  setAuthBusy(true);

  const email = els.authEmail.value.trim();
  const password = els.authPassword.value;
  const name = els.authName.value.trim() || email.split("@")[0];

  try {
    const result = state.authMode === "signup"
      ? await state.authClient.signUp.email({ email, password, name })
      : await state.authClient.signIn.email({ email, password });

    if (result?.error) {
      throw new Error(result.error.message || "Authentication failed.");
    }

    const session = await state.authClient.getSession();
    if (!session?.data?.session) {
      throw new Error("Signed in, but the session was not returned. Try again.");
    }

    await enterApp(session);
    toast(`Welcome back, ${session.data.user?.name || session.data.user?.email || "operator"}.`, "success");
  } catch (error) {
    showAuthError(readAuthError(error));
  } finally {
    setAuthBusy(false);
  }
}

function readAuthError(error) {
  const message = String(error?.message || error || "");
  if (/invalid email or password/i.test(message)) return "That email and password do not match an account.";
  if (/user already exists/i.test(message)) return "An account with that email already exists. Sign in instead.";
  if (/password/i.test(message) && /(short|length|8)/i.test(message)) return "Passwords must be at least 8 characters.";
  return message || "Authentication failed. Please try again.";
}

async function demoLogin() {
  els.authMode = "signin";
  setAuthMode("signin");
  els.authEmail.value = DEMO.email;
  els.authPassword.value = DEMO.password;
  showAuthError(null);
  els.authForm.requestSubmit();
}

async function signOut() {
  try {
    await state.authClient?.signOut();
  } catch (error) {
    console.warn("Sign out failed.", error);
  }
  stopRunPolling();
  disconnectHub();
  showLogin();
  toast("Signed out.", "info");
}

async function getToken(force = false) {
  if (!force &&
      state.token &&
      state.token.split(".").length === 3 &&
      Date.now() < state.tokenExpiresAt - 30_000) {
    return state.token;
  }

  const result = await state.authClient.getSession();
  let token = result?.data?.session?.token || null;

  if (!token || token.split(".").length !== 3) {
    token = await state.authClient.getJWTToken?.() ?? null;
  }

  if (!token) {
    throw new ApiError("Your session expired. Please sign in again.", 401);
  }

  state.token = token;
  state.tokenExpiresAt = tokenExpiry(token) ?? Date.now() + 5 * 60 * 1000;
  return token;
}

function tokenExpiry(token) {
  if (!token) return null;
  try {
    const payload = JSON.parse(atob(token.split(".")[1].replace(/-/g, "+").replace(/_/g, "/")));
    return typeof payload.exp === "number" ? payload.exp * 1000 : null;
  } catch {
    return null;
  }
}

function renderUserChip() {
  const name = state.user?.name || state.user?.email || "Operator";
  const email = state.user?.email || "";
  els.userName.textContent = name;
  els.userEmail.textContent = email;
  els.userEmail.title = email;
  els.userAvatar.textContent = initials(name);
}

function setAuthMode(mode) {
  state.authMode = mode;
  const signup = mode === "signup";
  for (const tab of $$(".auth-tab")) {
    const active = tab.dataset.authMode === mode;
    tab.classList.toggle("is-active", active);
    tab.setAttribute("aria-selected", String(active));
  }
  $$(".signup-only").forEach(element => { element.hidden = !signup; });
  els.authName.required = signup;
  els.authPassword.autocomplete = signup ? "new-password" : "current-password";
  els.authSubmit.querySelector(".btn-label").textContent = signup ? "Create account" : "Sign in";
}

function setAuthBusy(busy) {
  els.authSubmit.disabled = busy;
  els.demoLogin.disabled = busy;
  els.authSubmit.querySelector(".btn-label").textContent = busy
    ? "Working…"
    : state.authMode === "signup" ? "Create account" : "Sign in";
}

function showAuthError(message) {
  if (!message) {
    els.authError.hidden = true;
    els.authError.textContent = "";
    return;
  }
  els.authError.hidden = false;
  els.authError.textContent = message;
}

/* ------------------------------------------------------------------ API */

async function api(path, options = {}) {
  const method = options.method || "GET";
  const headers = { ...(options.headers || {}) };
  if (options.body && !headers["Content-Type"]) {
    headers["Content-Type"] = "application/json";
  }

  let token = await getToken(options.forceToken === true);

  const send = async currentToken => fetch(apiUrl(path), {
    ...options,
    headers: { ...headers, Authorization: `Bearer ${currentToken}` },
  });

  let response;
  try {
    response = await send(token);
  } catch (error) {
    throw new ApiError(`Network request failed: ${error.message}`, 0);
  }

  if (response.status === 401) {
    try {
      token = await getToken(true);
      response = await send(token);
    } catch {
      await sessionExpired();
      throw new ApiError("Your session expired. Please sign in again.", 401);
    }
  }

  return response;
}

async function apiJson(path, options = {}) {
  const response = await api(path, options);
  const body = await readJson(response);

  if (!response.ok) {
    if (response.status === 401) {
      throw new ApiError("Your session expired. Please sign in again.", 401, body);
    }
    throw new ApiError(problemMessage(body, response.status), response.status, body);
  }

  return body;
}

let expiredHandled = false;

async function sessionExpired() {
  if (expiredHandled) return;
  expiredHandled = true;
  toast("Your session expired. Sign in again to continue.", "error");
  showLogin();
  expiredHandled = false;
}

/* ------------------------------------------------------------------ workflows */

async function loadWorkflows() {
  state.workflows = await apiJson("/api/workflows");
  renderWorkflowList();
}

function renderWorkflowList() {
  const query = els.workflowSearch.value.trim().toLowerCase();
  const items = state.workflows.filter(item => !query || item.name.toLowerCase().includes(query));

  els.workflowCount.textContent = String(state.workflows.length);

  if (!items.length) {
    els.workflowList.innerHTML = `<div class="wf-empty">${
      state.workflows.length ? "No workflow matches that search." : "No workflows yet.<br />Create one to get started."
    }</div>`;
    return;
  }

  els.workflowList.innerHTML = items.map(item => `
    <button type="button" class="wf-item ${item.id === state.selectedId ? "is-active" : ""}" data-workflow-id="${item.id}">
      <span class="wf-item-top">
        <span class="wf-dot"></span>
        <span class="wf-name">${escapeHtml(item.name)}</span>
      </span>
      <span class="wf-meta">
        <span>${item.jobCount} ${item.jobCount === 1 ? "job" : "jobs"}</span>
        <span class="sep"></span>
        <span>${item.cronSchedule ? escapeHtml(item.cronSchedule) : "manual"}</span>
      </span>
    </button>
  `).join("");
}

async function selectWorkflow(workflowId) {
  if (!workflowId) return;

  state.selectedId = workflowId;
  localStorage.setItem(STORAGE.workflowId, workflowId);
  els.workflowSearch.blur();
  closeSidebar();
  renderWorkflowList();
  showView("overview");

  const seq = ++state.selectionSeq;
  els.overviewTitle.textContent = "Loading…";
  els.overviewSubtitle.textContent = "";
  els.jobsBody.innerHTML = "";
  els.runsList.innerHTML = '<div class="empty-state small">Loading runs…</div>';
  els.overviewDiagram.innerHTML = '<div class="empty-state">Loading DAG…</div>';

  try {
    const [definition, runs] = await Promise.all([
      apiJson(`/api/workflows/${encodeURIComponent(workflowId)}`),
      apiJson(`/api/workflows/${encodeURIComponent(workflowId)}/runs`).catch(() => []),
    ]);

    if (seq !== state.selectionSeq) return;

    state.definition = definition;
    state.runs = Array.isArray(runs) ? runs : [];
    renderOverview();
  } catch (error) {
    if (seq !== state.selectionSeq) return;
    if (error.status === 404) {
      toast("That workflow no longer exists or belongs to another account.", "error");
      state.selectedId = null;
      await loadWorkflows();
      if (state.workflows[0]) await selectWorkflow(state.workflows[0].id);
      else showView("empty");
      return;
    }
    toast(error.message, "error");
  }
}

async function refreshRuns() {
  if (!state.selectedId) return;
  try {
    state.runs = await apiJson(`/api/workflows/${encodeURIComponent(state.selectedId)}/runs`);
    renderOverview();
  } catch (error) {
    toast(error.message, "error");
  }
}

function renderOverview() {
  const definition = state.definition;
  if (!definition) return;

  els.overviewTitle.textContent = definition.name;
  els.overviewSubtitle.textContent = definition.cronSchedule
    ? `Scheduled workflow. Runs can also be triggered manually.`
    : "Manual workflow. Trigger a run whenever you need it.";
  els.overviewCrumb.textContent = definition.name;

  const lastRun = state.runs[0] || null;
  els.overviewLastStatus.textContent = lastRun ? lastRun.status : "no runs";
  els.overviewLastStatus.className = `pill ${lastRun ? lastRun.status : "no-runs"}`;

  els.overviewCron.textContent = definition.cronSchedule ? `cron ${definition.cronSchedule}` : "manual trigger";

  els.overviewMeta.innerHTML = [
    metaChip("Created", relativeTime(definition.createdAt), absoluteTime(definition.createdAt)),
    metaChip("Schedule", definition.cronSchedule ? escapeHtml(definition.cronSchedule) : "manual"),
    metaChip("Owner", "you"),
    metaChip("ID", `<code>${escapeHtml(definition.id.slice(0, 8))}…</code>`, definition.id),
  ].join("");

  els.statJobs.textContent = String(definition.jobs.length);
  els.statRuns.textContent = String(state.runs.length);
  els.statSucceeded.textContent = String(state.runs.filter(run => run.status === "Succeeded").length);
  els.statFailed.textContent = String(state.runs.filter(run => run.status === "Failed").length);

  els.jobsCaption.textContent = `${definition.jobs.length} ${definition.jobs.length === 1 ? "node" : "nodes"}`;
  els.jobsBody.innerHTML = definition.jobs.map(job => `
    <tr>
      <td><span class="task-key">${escapeHtml(job.taskKey)}</span></td>
      <td>${job.dependsOn.length
        ? `<span class="deps">${job.dependsOn.map(dep => `<span class="dep">${escapeHtml(dep)}</span>`).join("")}</span>`
        : '<span class="muted small">root</span>'}</td>
      <td>${job.maxRetries}</td>
      <td>${job.timeoutSeconds}s</td>
      <td class="payload"><pre>${escapeHtml(JSON.stringify(job.commandPayload))}</pre></td>
    </tr>
  `).join("");

  renderRunsList();
  renderDefinitionDiagram();
}

function renderRunsList() {
  if (!state.runs.length) {
    els.runsList.innerHTML = '<div class="empty-state small">No runs yet. Trigger this workflow to start streaming.</div>';
    return;
  }

  els.runsList.innerHTML = state.runs.map(run => {
    const duration = run.completedAt && run.startedAt
      ? `${Math.max(1, Math.round((new Date(run.completedAt) - new Date(run.startedAt)) / 1000))}s`
      : run.startedAt ? "running" : "queued";
    return `
      <div class="run-row">
        <div class="run-row-main">
          <div class="run-row-top">
            <span class="mini-status ${run.status}">${run.status}</span>
            <span class="run-row-time" title="${escapeHtml(absoluteTime(run.createdAt))}">${relativeTime(run.createdAt)}</span>
          </div>
          <div class="run-row-meta">
            <span>${run.succeeded}/${run.total} jobs succeeded</span>
            <span>·</span>
            <span>${duration}</span>
            ${run.failed ? `<span>·</span><span style="color:var(--red)">${run.failed} failed</span>` : ""}
          </div>
        </div>
        <button class="btn btn-ghost btn-sm run-open" data-run-id="${run.runId}">View</button>
      </div>
    `;
  }).join("");
}

/* ------------------------------------------------------------------ diagrams */

async function renderDefinitionDiagram() {
  const definition = state.definition;
  if (!definition) return;

  const graph = buildDefinitionGraph(definition);
  await renderMermaid(els.overviewDiagram, graph, `definition-${definition.id}`);
}

async function renderBuilderDiagram(definition) {
  if (!definition || !Array.isArray(definition.jobs) || !definition.jobs.length) {
    els.builderDiagram.innerHTML = '<div class="empty-state">Paste or load a definition to preview the DAG.</div>';
    els.builderJobCount.textContent = "0 jobs";
    return;
  }

  els.builderJobCount.textContent = `${definition.jobs.length} ${definition.jobs.length === 1 ? "job" : "jobs"}`;
  await renderMermaid(els.builderDiagram, buildDefinitionGraph(definition), `builder-${Date.now()}`);
}

function buildDefinitionGraph(definition) {
  const jobs = Array.isArray(definition.jobs) ? definition.jobs : [];
  const ids = new Map();
  const lines = [
    "flowchart LR",
    "  classDef definition fill:#16202f,stroke:#3b4d6b,color:#e8eef8",
  ];

  jobs.forEach((job, index) => {
    const id = `n${index}`;
    ids.set(job.taskKey, id);
    const type = job.commandPayload?.type || "task";
    lines.push(`  ${id}["<b>${escapeLabel(job.taskKey)}</b><br/><span class='node-status'>${escapeLabel(type)}</span>"]`);
  });

  for (const job of jobs) {
    const to = ids.get(job.taskKey);
    for (const dep of job.dependsOn || []) {
      const from = ids.get(dep);
      if (from && to) lines.push(`  ${from} --> ${to}`);
    }
  }

  for (const job of jobs) {
    const id = ids.get(job.taskKey);
    if (id) lines.push(`  class ${id} definition`);
  }

  return lines.join("\n");
}

async function renderRunDiagram(run) {
  const signature = run.nodes.map(node => `${node.taskKey}:${node.status}:${node.attemptCount}`).join("|");
  if (state.activeRunSignature === signature && els.runDiagram.dataset.runId === run.runId) {
    return;
  }
  state.activeRunSignature = signature;
  els.runDiagram.dataset.runId = run.runId;

  const ids = new Map();
  const lines = [
    "flowchart LR",
    "  classDef stateBlocked fill:#26334a,stroke:#48566b,color:#e2e8f0",
    "  classDef stateReady fill:#7c3f04,stroke:#f59e0b,color:#fff7ed",
    "  classDef stateLeased fill:#1e3a8a,stroke:#60a5fa,color:#eff6ff",
    "  classDef stateRunning fill:#1d4ed8,stroke:#93c5fd,color:#eff6ff",
    "  classDef stateSucceeded fill:#065f46,stroke:#34d399,color:#ecfdf5",
    "  classDef stateFailed fill:#7f1d1d,stroke:#f87171,color:#fef2f2",
    "  classDef stateSkipped fill:#374151,stroke:#6b7280,color:#e5e7eb",
  ];

  run.nodes.forEach((node, index) => {
    ids.set(node.taskKey, `n${index}`);
    const attempts = `${node.attemptCount}/${node.maxRetries + 1}`;
    lines.push(`  n${index}["<b>${escapeLabel(node.taskKey)}</b><br/><span class='node-status'>${escapeLabel(node.status)} · ${attempts}</span>"]`);
  });

  for (const edge of run.edges) {
    const from = ids.get(edge.from);
    const to = ids.get(edge.to);
    if (from && to) lines.push(`  ${from} --> ${to}`);
  }

  for (const node of run.nodes) {
    const id = ids.get(node.taskKey);
    if (id) lines.push(`  class ${id} state${node.status}`);
  }

  await renderMermaid(els.runDiagram, lines.join("\n"), `run-${run.runId}-${hash(signature)}`);
}

async function renderMermaid(container, graph, key) {
  if (!state.mermaid) {
    container.innerHTML = '<div class="empty-state">Mermaid could not be loaded, but the run state and logs are still available.</div>';
    return;
  }

  const renderId = `dagforge-${key}-${Date.now()}`.replace(/[^a-zA-Z0-9_-]/g, "");
  try {
    const { svg } = await state.mermaid.render(renderId, graph);
    container.innerHTML = svg;
  } catch (error) {
    console.warn("Mermaid render failed.", error);
    container.innerHTML = `<div class="empty-state">Could not render the DAG: ${escapeHtml(error.message)}</div>`;
  }
}

/* ------------------------------------------------------------------ builder */

function openBuilder(source) {
  const definition = source
    ? clone(source)
    : clone(TEMPLATES.release);

  if (source) {
    definition.name = `${definition.name || "workflow"} copy`;
  }

  els.builderName.value = definition.name || "";
  els.builderCron.value = definition.cronSchedule || "";
  els.builderJson.value = JSON.stringify(definition, null, 2);
  updateBuilderPreview();
  showView("builder");
  closeSidebar();
  els.builderName.focus();
  els.builderName.select();
}

function updateBuilderPreview() {
  const raw = els.builderJson.value;
  let definition = null;

  try {
    definition = JSON.parse(raw);
    if (!definition || typeof definition !== "object" || Array.isArray(definition)) {
      throw new Error("The definition must be a JSON object.");
    }
    if (!Array.isArray(definition.jobs) || definition.jobs.length === 0) {
      throw new Error("The definition must contain at least one job.");
    }

    const keys = new Set();
    for (const job of definition.jobs) {
      if (!job || typeof job.taskKey !== "string" || !job.taskKey) {
        throw new Error("Every job needs a string taskKey.");
      }
      if (keys.has(job.taskKey)) {
        throw new Error(`Duplicate taskKey "${job.taskKey}".`);
      }
      keys.add(job.taskKey);
    }
    for (const job of definition.jobs) {
      for (const dep of job.dependsOn || []) {
        if (!keys.has(dep)) throw new Error(`"${job.taskKey}" depends on unknown task "${dep}".`);
      }
    }

    els.builderValidation.textContent = "valid";
    els.builderValidation.classList.remove("invalid");
  } catch (error) {
    els.builderValidation.textContent = error.message;
    els.builderValidation.classList.add("invalid");
    els.builderDiagram.innerHTML = `<div class="empty-state">${escapeHtml(error.message)}</div>`;
    els.builderJobCount.textContent = "—";
    els.builderNotes.innerHTML = "";
    return;
  }

  if (!definition.name) definition.name = els.builderName.value.trim() || "untitled-workflow";
  renderBuilderDiagram(definition);

  const roots = definition.jobs.filter(job => !job.dependsOn?.length).length;
  const terminals = definition.jobs.filter(job =>
    !definition.jobs.some(candidate => (candidate.dependsOn || []).includes(job.taskKey))).length;

  els.builderNotes.innerHTML = [
    note(`${roots} root ${roots === 1 ? "job" : "jobs"} unlock immediately when a run starts.`),
    note(`${terminals} terminal ${terminals === 1 ? "job" : "jobs"} determine when the run can complete.`),
    note("Workers lease ready jobs; failures retry up to maxRetries with the original payload."),
  ].join("");
}

async function createWorkflow() {
  let definition;
  try {
    definition = JSON.parse(els.builderJson.value);
  } catch (error) {
    toast(`Invalid JSON: ${error.message}`, "error");
    return;
  }

  if (els.builderName.value.trim()) definition.name = els.builderName.value.trim();
  if (els.builderCron.value.trim()) definition.cronSchedule = els.builderCron.value.trim();
  else delete definition.cronSchedule;

  setBusy(els.createBtn, true);
  try {
    const created = await apiJson("/api/workflows", {
      method: "POST",
      body: JSON.stringify(definition),
    });

    toast(`Created “${created.name}” with ${created.jobs.length} jobs.`, "success");
    await loadWorkflows();
    await selectWorkflow(created.id);
  } catch (error) {
    toast(error.message, "error");
  } finally {
    setBusy(els.createBtn, false);
  }
}

async function duplicateSelected() {
  if (!state.definition) return;
  const source = await apiJson(`/api/workflows/${encodeURIComponent(state.definition.id)}`);
  openBuilder(source);
}

/* ------------------------------------------------------------------ runs */

async function triggerSelected() {
  if (!state.selectedId) return;
  await triggerWorkflow(state.selectedId);
}

async function triggerWorkflow(workflowId) {
  setBusy(els.runBtn, true);
  setBusy(els.runAgainBtn, true);
  try {
    const run = await apiJson(`/api/workflows/${encodeURIComponent(workflowId)}/trigger`, { method: "POST" });
    toast("Run started. Streaming worker output…", "success");
    await startRun(run);
  } catch (error) {
    toast(error.message, "error");
  } finally {
    setBusy(els.runBtn, false);
    setBusy(els.runAgainBtn, false);
  }
}

async function startRun(run) {
  stopRunPolling();
  state.runSeq += 1;
  state.activeRun = run;
  state.activeRunSignature = "";
  els.runDiagram.dataset.runId = "";
  clearLogs();
  state.logsRunId = run.runId;

  localStorage.setItem(STORAGE.runId, run.runId);
  localStorage.setItem(STORAGE.workflowId, run.workflowDefinitionId);
  state.selectedId = run.workflowDefinitionId;

  if (!state.definition || state.definition.id !== run.workflowDefinitionId) {
    try {
      state.definition = await apiJson(`/api/workflows/${encodeURIComponent(run.workflowDefinitionId)}`);
      state.runs = await apiJson(`/api/workflows/${encodeURIComponent(run.workflowDefinitionId)}/runs`).catch(() => []);
    } catch {
      /* the run payload already carries the DAG */
    }
  }

  renderRun(run);
  showView("run");
  renderWorkflowList();
  await joinRun(run.runId);
  scheduleRunPolling(run);
}

async function loadRun(runId) {
  if (!runId) return;
  try {
    const run = await apiJson(`/api/runs/${encodeURIComponent(runId)}`);
    const isNew = state.activeRun?.runId !== run.runId;
    state.activeRun = run;
    state.selectedId = run.workflowDefinitionId;
    localStorage.setItem(STORAGE.workflowId, run.workflowDefinitionId);
    localStorage.setItem(STORAGE.runId, run.runId);

    if (isNew) {
      state.activeRunSignature = "";
      els.runDiagram.dataset.runId = "";
      clearLogs();
      state.logsRunId = run.runId;
      appendHistoricalLogs(run);
    }

    renderRun(run);
    showView("run");
    await joinRun(run.runId);
  } catch (error) {
    toast(error.message, "error");
  }
}

function renderRun(run) {
  state.activeRun = run;
  els.runTitle.textContent = run.workflowName;
  els.runId.textContent = run.runId;
  els.runStatus.textContent = run.status;
  els.runStatus.className = `pill ${run.status}`;
  els.logBadge.textContent = run.status;
  els.runBackWorkflow.textContent = run.workflowName;

  if (state.logsRunId !== run.runId) {
    clearLogs();
    state.logsRunId = run.runId;
    appendHistoricalLogs(run);
  }

  renderRunCounts(run);
  renderRunTimes(run);
  renderRunDiagram(run);

  if (TERMINAL.has(run.status)) {
    stopRunPolling();
    if (state.runs.length) refreshRuns();
  } else {
    scheduleRunPolling(run);
  }
}

function renderRunCounts(run) {
  const counts = run.counts;
  const entries = [
    ["blocked", counts.blocked],
    ["ready", counts.ready],
    ["running", counts.leased + counts.running],
    ["succeeded", counts.succeeded],
    ["failed", counts.failed],
    ["skipped", counts.skipped],
  ];

  els.runCounts.innerHTML = entries
    .filter(([, value]) => value > 0)
    .map(([kind, value]) => `<span class="count ${kind}"><b>${value}</b>${kind}</span>`)
    .join("") || `<span class="count"><b>${counts.total}</b>nodes</span>`;
}

function renderRunTimes(run) {
  const parts = [`created ${relativeTime(run.createdAt)}`];
  if (run.startedAt) parts.push(`started ${absoluteTime(run.startedAt)}`);
  if (run.completedAt) {
    parts.push(`finished ${absoluteTime(run.completedAt)}`);
    const seconds = Math.max(1, Math.round((new Date(run.completedAt) - new Date(run.startedAt)) / 1000));
    parts.push(`${seconds}s total`);
  }
  els.runTimes.textContent = parts.join(" · ");
}

function scheduleRunPolling(run) {
  stopRunPolling();
  if (!run || TERMINAL.has(run.status)) return;

  state.runPollTimer = setInterval(async () => {
    const active = state.activeRun;
    if (!active || TERMINAL.has(active.status)) {
      stopRunPolling();
      return;
    }
    try {
      const fresh = await apiJson(`/api/runs/${encodeURIComponent(active.runId)}`);
      state.activeRun = fresh;
      renderRun(fresh);
    } catch (error) {
      if (error.status !== 401) console.warn("Run poll failed.", error);
    }
  }, 2000);
}

function stopRunPolling() {
  if (state.runPollTimer) {
    clearInterval(state.runPollTimer);
    state.runPollTimer = null;
  }
}

/* ------------------------------------------------------------------ SignalR */

async function connectHub() {
  if (typeof signalR === "undefined") {
    setConnection("offline", "SignalR unavailable");
    return;
  }

  disconnectHub();

  const connection = new signalR.HubConnectionBuilder()
    .withUrl(apiUrl("/hubs/executions"), {
      accessTokenFactory: () => getToken(),
      withCredentials: false,
    })
    .withAutomaticReconnect([0, 2000, 5000, 10000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();

  connection.on("ExecutionLog", event => {
    if (!state.activeRun || event.workflowRunId !== state.activeRun.runId) return;
    const node = state.activeRun.nodes.find(item => item.executionId === event.jobExecutionId);
    const taskKey = node?.taskKey || event.jobExecutionId.slice(0, 8);
    appendLog(`[${taskKey}] ${event.content}`, event.isStderr ? "stderr" : "");
  });

  connection.on("JobCompleted", event => {
    if (!state.activeRun || event.workflowRunId !== state.activeRun.runId) return;
    const node = state.activeRun.nodes.find(item => item.executionId === event.jobExecutionId);
    const taskKey = node?.taskKey || event.jobExecutionId.slice(0, 8);
    const kind = event.status === "Succeeded" ? "success" : event.status === "Failed" ? "failure" : "system";
    appendLog(`[${taskKey}] ${event.status} · run ${event.workflowRunStatus}`, kind);
    scheduleRefresh();
  });

  connection.onreconnecting(() => setConnection("connecting", "reconnecting"));
  connection.onreconnected(async () => {
    setConnection("live", "live");
    if (state.activeRun) await joinRun(state.activeRun.runId);
  });
  connection.onclose(() => {
    setConnection("offline", "offline");
    scheduleHubRetry();
  });

  try {
    await connection.start();
    state.connection = connection;
    setConnection("live", "live");
    if (state.activeRun) await joinRun(state.activeRun.runId);
  } catch (error) {
    console.warn("SignalR connection failed.", error);
    setConnection("offline", "offline");
    scheduleHubRetry();
  }
}

function scheduleHubRetry() {
  if (state.hubRetryTimer || els.app.hidden) return;
  state.hubRetryTimer = setTimeout(async () => {
    state.hubRetryTimer = null;
    if (els.app.hidden) return;
    try {
      await getToken(true);
      await connectHub();
    } catch {
      scheduleHubRetry();
    }
  }, 5000);
}

function disconnectHub() {
  if (state.hubRetryTimer) {
    clearTimeout(state.hubRetryTimer);
    state.hubRetryTimer = null;
  }
  state.joinedRunId = null;
  const connection = state.connection;
  state.connection = null;
  if (connection) {
    connection.stop().catch(() => {});
  }
}

async function joinRun(runId) {
  const connection = state.connection;
  if (!connection || connection.state !== signalR.HubConnectionState.Connected) return;

  try {
    if (state.joinedRunId && state.joinedRunId !== runId) {
      await connection.invoke("LeaveRun", state.joinedRunId).catch(() => {});
    }
    if (state.joinedRunId !== runId) {
      await connection.invoke("JoinRun", runId);
      state.joinedRunId = runId;
    }
  } catch (error) {
    console.warn("Could not join the run group.", error);
  }
}

function setConnection(kind, text) {
  state.connectionState = kind;
  els.connectionBadge.className = `badge ${kind}`;
  els.connectionText.textContent = text;
}

function scheduleRefresh() {
  if (state.refreshTimer) return;
  state.refreshTimer = setTimeout(async () => {
    state.refreshTimer = null;
    if (!state.activeRun) return;
    try {
      const fresh = await apiJson(`/api/runs/${encodeURIComponent(state.activeRun.runId)}`);
      state.activeRun = fresh;
      renderRun(fresh);
    } catch (error) {
      console.warn("Refresh after event failed.", error);
    }
  }, 300);
}

/* ------------------------------------------------------------------ logs */

function appendHistoricalLogs(run) {
  const already = new Set(state.logLines);
  for (const node of run.nodes) {
    if (!node.logs) continue;
    for (const line of node.logs.split(/\r?\n/)) {
      if (!line) continue;
      const text = `[${node.taskKey}] ${line}`;
      if (already.has(text)) continue;
      appendLog(text, node.status === "Failed" ? "failure" : "");
    }
  }
}

function appendLog(text, kind) {
  state.logLines.push(text);
  if (state.logLines.length > 4000) state.logLines.shift();

  const empty = els.logBody.querySelector(".log-empty");
  if (empty) empty.remove();

  const line = document.createElement("div");
  line.className = `log-line ${kind || ""}`.trim();

  const stamp = document.createElement("span");
  stamp.className = "stamp";
  stamp.textContent = new Date().toLocaleTimeString([], { hour12: false });

  const content = document.createElement("span");
  const match = /^\[([^\]]+)\]\s*([\s\S]*)$/.exec(text);
  if (match) {
    const tag = document.createElement("span");
    tag.className = "tag";
    tag.textContent = `[${match[1]}]`;
    content.append(tag, document.createTextNode(` ${match[2]}`));
  } else {
    content.textContent = text;
  }

  line.append(stamp, content);
  els.logBody.appendChild(line);

  while (els.logBody.children.length > 2000) {
    els.logBody.firstElementChild.remove();
  }

  if (state.logAutoscroll) {
    els.logBody.scrollTop = els.logBody.scrollHeight;
  }
}

function clearLogs() {
  state.logLines = [];
  state.logsRunId = null;
  els.logBody.innerHTML = '<div class="log-empty">Waiting for worker output…</div>';
}

function downloadLogs() {
  if (!state.logLines.length) {
    toast("There is no output to download yet.", "info");
    return;
  }

  const blob = new Blob([state.logLines.join("\n")], { type: "text/plain" });
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement("a");
  anchor.href = url;
  anchor.download = `dagforge-${state.activeRun?.runId || "run"}.log`;
  anchor.click();
  URL.revokeObjectURL(url);
}

/* ------------------------------------------------------------------ views */

function showView(name) {
  state.view = name;
  els.overview.hidden = name !== "overview";
  els.builder.hidden = name !== "builder";
  els.runView.hidden = name !== "run";
  els.emptyView.hidden = name !== "empty";
  $("#main").scrollTop = 0;
  closeSidebar();
}

function openHome() {
  if (state.selectedId) {
    selectWorkflow(state.selectedId);
  } else if (state.workflows[0]) {
    selectWorkflow(state.workflows[0].id);
  } else {
    showView("empty");
  }
}

function toggleSidebar(force) {
  const open = force ?? !els.sidebar.classList.contains("open");
  els.sidebar.classList.toggle("open", open);
}

function closeSidebar() {
  els.sidebar.classList.remove("open");
}

/* ------------------------------------------------------------------ events */

function wireEvents() {
  els.authForm.addEventListener("submit", handleAuthSubmit);
  els.demoLogin.addEventListener("click", demoLogin);
  $$(".auth-tab").forEach(tab => tab.addEventListener("click", () => setAuthMode(tab.dataset.authMode)));

  els.signoutBtn.addEventListener("click", signOut);
  els.menuBtn.addEventListener("click", () => toggleSidebar());
  els.brandLink.addEventListener("click", event => { event.preventDefault(); openHome(); });

  els.workflowSearch.addEventListener("input", renderWorkflowList);
  els.newWorkflowBtn.addEventListener("click", () => openBuilder());
  els.emptyNewBtn.addEventListener("click", () => openBuilder());

  els.workflowList.addEventListener("click", event => {
    const item = event.target.closest("[data-workflow-id]");
    if (item) selectWorkflow(item.dataset.workflowId);
  });

  els.runBtn.addEventListener("click", triggerSelected);
  els.runAgainBtn.addEventListener("click", () => {
    const workflowId = state.activeRun?.workflowDefinitionId || state.selectedId;
    if (workflowId) triggerWorkflow(workflowId);
  });
  els.duplicateBtn.addEventListener("click", duplicateSelected);
  els.refreshRunsBtn.addEventListener("click", refreshRuns);

  els.createBtn.addEventListener("click", createWorkflow);
  els.builderCancel.addEventListener("click", openHome);
  els.templateRow.addEventListener("click", event => {
    const card = event.target.closest("[data-template]");
    if (!card) return;
    const template = TEMPLATES[card.dataset.template];
    if (!template) return;
    els.builderName.value = template.name;
    els.builderCron.value = template.cronSchedule || "";
    els.builderJson.value = JSON.stringify(template, null, 2);
    updateBuilderPreview();
  });

  els.builderJson.addEventListener("input", () => {
    clearTimeout(state.builderTimer);
    state.builderTimer = setTimeout(updateBuilderPreview, 220);
  });

  els.runsList.addEventListener("click", event => {
    const button = event.target.closest("[data-run-id]");
    if (button) loadRun(button.dataset.runId);
  });

  els.runBackWorkflow.addEventListener("click", openHome);
  els.copyRunBtn.addEventListener("click", async () => {
    if (!state.activeRun) return;
    await copyText(state.activeRun.runId);
    toast("Run id copied.", "success");
  });

  els.logAutoscroll.addEventListener("change", () => {
    state.logAutoscroll = els.logAutoscroll.checked;
    if (state.logAutoscroll) els.logBody.scrollTop = els.logBody.scrollHeight;
  });
  els.logDownloadBtn.addEventListener("click", downloadLogs);
  els.logClearBtn.addEventListener("click", clearLogs);
  els.logToggleBtn.addEventListener("click", () => {
    const collapsed = els.logPanel.classList.toggle("collapsed");
    els.logToggleBtn.textContent = collapsed ? "Expand" : "Collapse";
  });

  $$("[data-action='home']").forEach(button => button.addEventListener("click", openHome));

  document.addEventListener("keydown", event => {
    const tag = event.target?.tagName?.toLowerCase();
    const typing = tag === "input" || tag === "textarea" || tag === "select" || event.target?.isContentEditable;

    if (event.key === "/" && !typing) {
      event.preventDefault();
      els.workflowSearch.focus();
      els.workflowSearch.select();
    }

    if (event.key === "Escape") {
      if (!els.app.hidden) {
        if (els.sidebar.classList.contains("open")) closeSidebar();
        else if (state.view === "builder") openHome();
      }
    }
  });
}

/* ------------------------------------------------------------------ helpers */

function metaChip(label, value, title) {
  return `<span class="meta-chip"${title ? ` title="${escapeHtml(title)}"` : ""}>${escapeHtml(label)} <b>${value}</b></span>`;
}

function note(text) {
  return `<div class="note-row"><span class="bullet"></span><span>${escapeHtml(text)}</span></div>`;
}

function setBusy(button, busy) {
  if (!button) return;
  button.disabled = busy;
  if (!button.dataset.label) {
    button.dataset.label = button.innerHTML;
  }
  if (busy) {
    button.innerHTML = '<span class="spin">◌</span> Working…';
  } else {
    button.innerHTML = button.dataset.label;
  }
}

function toast(message, kind = "info") {
  const element = document.createElement("div");
  element.className = `toast ${kind}`;
  element.textContent = message;
  els.toastStack.appendChild(element);

  setTimeout(() => {
    element.classList.add("is-leaving");
    setTimeout(() => element.remove(), 180);
  }, 4500);
}

async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    const input = document.createElement("textarea");
    input.value = text;
    document.body.appendChild(input);
    input.select();
    document.execCommand("copy");
    input.remove();
  }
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

function problemMessage(body, status) {
  if (!body) return `HTTP ${status}`;
  const detail = body.detail || body.title || `HTTP ${status}`;
  return body.code ? `${body.code}: ${detail}` : detail;
}

function relativeTime(value) {
  if (!value) return "—";
  const target = new Date(value).getTime();
  const diff = target - Date.now();
  const abs = Math.abs(diff);
  const formatter = new Intl.RelativeTimeFormat(undefined, { numeric: "auto" });

  if (abs < 60_000) return "just now";
  if (abs < 3_600_000) return formatter.format(Math.round(diff / 60_000), "minute");
  if (abs < 86_400_000) return formatter.format(Math.round(diff / 3_600_000), "hour");
  if (abs < 604_800_000) return formatter.format(Math.round(diff / 86_400_000), "day");
  return new Date(value).toLocaleDateString([], { month: "short", day: "numeric", year: "numeric" });
}

function absoluteTime(value) {
  if (!value) return "—";
  return new Date(value).toLocaleString([], {
    year: "numeric", month: "short", day: "numeric",
    hour: "2-digit", minute: "2-digit", second: "2-digit",
  });
}

function initials(value) {
  return String(value || "?")
    .split(/[\s@._-]+/)
    .filter(Boolean)
    .slice(0, 2)
    .map(part => part[0]?.toUpperCase() || "")
    .join("") || "?";
}

function escapeLabel(value) {
  return String(value)
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

function escapeHtml(value) {
  return escapeLabel(value);
}

function hash(value) {
  let result = 0;
  for (let index = 0; index < value.length; index += 1) {
    result = (result * 31 + value.charCodeAt(index)) | 0;
  }
  return Math.abs(result).toString(36);
}

function clone(value) {
  return JSON.parse(JSON.stringify(value));
}

boot().catch(error => {
  console.error(error);
  showAuthError(error.message || "The dashboard could not start.");
});
