import { useEffect, useRef, useState } from "react";

import type { HubStatus } from "../lib/signalr";
import { formatDuration, durationMs, relativeTime } from "../lib/format";
import type { CurrentUser, RunSummary, WorkflowSummary } from "../lib/types";
import { initials } from "../lib/format";
import { WorkflowMenu } from "./WorkflowMenu";

type View = "editor" | "history";

interface Props {
  user: CurrentUser;
  workflows: WorkflowSummary[];
  selectedId: string | null;
  creating: boolean;
  name: string;
  cron: string | null;
  dirty: boolean;
  saving: boolean;
  running: boolean;
  view: View;
  runs: RunSummary[];
  activeRunId: string | null;
  connection: HubStatus;
  onNameChange: (value: string) => void;
  onCronChange: (value: string | null) => void;
  onSelectWorkflow: (id: string) => void;
  onNewWorkflow: () => void;
  onViewChange: (view: View) => void;
  onSelectRun: (runId: string) => void;
  onSave: () => void;
  onRun: () => void;
  onSignOut: () => void;
}

export function TopBar(props: Props) {
  const {
    user,
    workflows,
    selectedId,
    creating,
    name,
    cron,
    dirty,
    saving,
    running,
    view,
    runs,
    activeRunId,
    connection,
    onNameChange,
    onCronChange,
    onSelectWorkflow,
    onNewWorkflow,
    onViewChange,
    onSelectRun,
    onSave,
    onRun,
    onSignOut,
  } = props;

  return (
    <header className="topbar">
      <div className="topbar-left">
        <WorkflowMenu
          workflows={workflows}
          selectedId={selectedId}
          onSelect={onSelectWorkflow}
          onNew={onNewWorkflow}
        />

        <span className="crumb-sep" aria-hidden="true">
          /
        </span>

        {creating ? <span className="crumb-sep" aria-hidden="true">/</span> : null}

        <input
          className="title-input"
          value={name}
          onChange={event => onNameChange(event.target.value)}
          aria-label="Workflow name"
          spellCheck={false}
        />

        <CronBadge cron={cron} onChange={onCronChange} disabled={creating} />
      </div>

      <div className="topbar-center">
        <div className="segmented" role="tablist" aria-label="Workspace view">
          <button
            type="button"
            role="tab"
            aria-selected={view === "editor"}
            className={view === "editor" ? "is-active" : ""}
            onClick={() => onViewChange("editor")}
          >
            Editor
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={view === "history"}
            className={view === "history" ? "is-active" : ""}
            onClick={() => onViewChange("history")}
          >
            Run History<span className="seg-count">{runs.length}</span>
          </button>
        </div>
      </div>

      <div className="topbar-right">
        <RunSelector
          runs={runs}
          activeRunId={activeRunId}
          onSelect={onSelectRun}
        />

        {dirty ? (
          <button
            type="button"
            className="btn btn-save"
            onClick={onSave}
            disabled={saving}
            aria-label="Save DAG"
            title="Save DAG changes (⌘S)"
          >
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
              <path d="M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2Z" />
              <path d="M17 21v-8H7v8M7 3v5h8" />
            </svg>
            <span className="btn-label">Save DAG</span>
          </button>
        ) : null}

        <button
          type="button"
          className="btn btn-primary"
          onClick={onRun}
          disabled={running || creating}
          title="Trigger a run (⌘↵)"
        >
          <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
            <path d="M8 5v14l11-7z" />
          </svg>
          Run
        </button>

        <span
          className={`conn ${connection}`}
          title={`Live execution feed: ${connection}`}
        >
          <span className="dot" aria-hidden="true" />
          <span className="conn-label">
            {connection === "live" ? "live" : connection === "connecting" ? "syncing" : "offline"}
          </span>
        </span>

        <span className="topbar-sep" aria-hidden="true" />

        <span className="user-chip" title={user.email ?? undefined}>
          <span className="avatar" aria-hidden="true">
            {initials(user.name ?? user.email)}
          </span>
          <span className="user-meta">
            <span className="name">{user.name ?? user.email ?? "Operator"}</span>
            <span className="email">{user.email ?? ""}</span>
          </span>
        </span>

        <button
          type="button"
          className="btn btn-ghost btn-icon"
          onClick={onSignOut}
          aria-label="Sign out"
          title="Sign out"
        >
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
            <path d="M15 4h3a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-3M10 17l5-5-5-5M15 12H3" />
          </svg>
        </button>
      </div>
    </header>
  );
}

/* --------------------------------------------------------------- cron badge */

function CronBadge({
  cron,
  onChange,
  disabled,
}: {
  cron: string | null;
  onChange: (value: string | null) => void;
  disabled: boolean;
}) {
  const [open, setOpen] = useState(false);
  const [draft, setDraft] = useState(cron ?? "");
  const containerRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!open) return;
    setDraft(cron ?? "");

    const onPointerDown = (event: PointerEvent) => {
      if (!containerRef.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") setOpen(false);
    };

    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    inputRef.current?.focus();

    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [open, cron]);

  const apply = (value: string | null) => {
    onChange(value);
    setOpen(false);
  };

  return (
    <div className="popover" ref={containerRef}>
      <button
        type="button"
        className="chip"
        disabled={disabled}
        aria-expanded={open}
        title={cron ? `Scheduled: ${cron}` : "Manual trigger — click to add a schedule"}
        onClick={() => setOpen(value => !value)}
      >
        <span className={`status-dot ${cron ? "Ready" : "Skipped"}`} aria-hidden="true" />
        <span className="mono">{cron ?? "manual"}</span>
      </button>

      {open ? (
        <div className="dropdown dropdown-left" style={{ minWidth: 300 }} role="dialog" aria-label="Schedule">
          <div className="dropdown-title">Cron schedule</div>
          <div className="field" style={{ marginBottom: 10 }}>
            <input
              ref={inputRef}
              className="input mono"
              value={draft}
              placeholder="0 2 * * *"
              spellCheck={false}
              aria-label="Cron expression"
              onChange={event => setDraft(event.target.value)}
              onKeyDown={event => {
                if (event.key === "Enter") apply(draft.trim() || null);
              }}
            />
            <span className="field-hint">Leave empty for a manual-only workflow.</span>
          </div>
          <div style={{ display: "flex", gap: 8 }}>
            <button type="button" className="btn" style={{ flex: 1 }} onClick={() => apply(draft.trim() || null)}>
              Apply
            </button>
            <button type="button" className="btn btn-ghost" onClick={() => apply(null)}>
              Clear
            </button>
          </div>
        </div>
      ) : null}
    </div>
  );
}

/* ------------------------------------------------------------- run selector */

function RunSelector({
  runs,
  activeRunId,
  onSelect,
}: {
  runs: RunSummary[];
  activeRunId: string | null;
  onSelect: (runId: string) => void;
}) {
  const [open, setOpen] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;

    const onPointerDown = (event: PointerEvent) => {
      if (!containerRef.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") setOpen(false);
    };

    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [open]);

  const active = runs.find(run => run.runId === activeRunId) ?? null;

  const label = active
    ? `Run #${runNumber(runs, active.runId)} · ${active.status} · ${formatDuration(
        durationMs(active.startedAt, active.completedAt),
      )}`
    : runs.length
      ? `Latest · ${runs[0].status}`
      : "No runs yet";

  return (
    <div className="run-select" ref={containerRef}>
      <button
        type="button"
        aria-expanded={open}
        aria-haspopup="menu"
        disabled={runs.length === 0}
        title="Select a run to inspect"
        onClick={() => setOpen(value => !value)}
      >
        <span className={`status-dot ${active?.status ?? "Skipped"}`} aria-hidden="true" />
        <span className="run-select-label">{label}</span>
        <svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.5" aria-hidden="true">
          <path d="m6 9 6 6 6-6" />
        </svg>
      </button>

      {open ? (
        <div className="dropdown" role="menu">
          <div className="dropdown-title">Recent runs</div>
          {runs.slice(0, 20).map(run => (
            <button
              key={run.runId}
              type="button"
              role="menuitem"
              className={`dropdown-item${run.runId === activeRunId ? " is-active" : ""}`}
              onClick={() => {
                setOpen(false);
                onSelect(run.runId);
              }}
            >
              <span className={`status-dot ${run.status}`} aria-hidden="true" />
              <span className="grow">
                Run #{runNumber(runs, run.runId)} · {run.status}
              </span>
              <span className="meta">
                {formatDuration(durationMs(run.startedAt, run.completedAt))} · {relativeTime(run.createdAt)}
              </span>
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}

/** Stable ordinal: runs arrive newest first, so the newest run has the highest number. */
function runNumber(runs: RunSummary[], runId: string): number {
  const index = runs.findIndex(run => run.runId === runId);
  return index < 0 ? runs.length : runs.length - index;
}
