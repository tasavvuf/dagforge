import { durationMs, formatDuration, relativeTime, absoluteTime } from "../lib/format";
import type { RunSummary } from "../lib/types";

interface Props {
  runs: RunSummary[];
  activeRunId: string | null;
  onSelectRun: (runId: string) => void;
}

/** Run History table: one row per run, click to project it onto the canvas. */
export function RunHistory({ runs, activeRunId, onSelectRun }: Props) {
  if (runs.length === 0) {
    return (
      <div className="history">
        <div className="empty-state">
          <h3>No runs yet</h3>
          <p>Trigger this workflow with the Run button and its executions will appear here.</p>
          <span className="hint">⌘ ↵ to run</span>
        </div>
      </div>
    );
  }

  return (
    <div className="history">
      <div className="history-head">
        <h2>Run History</h2>
        <span className="sub">
          {runs.length} run{runs.length === 1 ? "" : "s"} · newest first
        </span>
      </div>

      <table className="run-table">
        <thead>
          <tr>
            <th>Run</th>
            <th>Status</th>
            <th>Progress</th>
            <th style={{ textAlign: "right" }}>Duration</th>
            <th>Started</th>
            <th>When</th>
          </tr>
        </thead>
        <tbody>
          {runs.map((run, index) => {
            const total = run.total || 0;
            const done = run.succeeded + run.failed;
            return (
              <tr
                key={run.runId}
                onClick={() => onSelectRun(run.runId)}
                aria-selected={run.runId === activeRunId}
                style={
                  run.runId === activeRunId ? { background: "var(--card)" } : undefined
                }
              >
                <td className="mono">#{runs.length - index}</td>
                <td>
                  <span className={`chip ${run.status}`}>
                    <span className={`status-dot ${run.status}`} aria-hidden="true" />
                    {run.status}
                  </span>
                </td>
                <td className="mono">
                  {done}/{total}
                  {run.failed > 0 ? <span style={{ color: "#fca5a5" }}> · {run.failed} failed</span> : null}
                </td>
                <td className="num">
                  {formatDuration(durationMs(run.startedAt, run.completedAt))}
                </td>
                <td className="mono" title={absoluteTime(run.startedAt ?? run.createdAt)}>
                  {run.startedAt ? absoluteTime(run.startedAt) : "—"}
                </td>
                <td className="mono" title={absoluteTime(run.createdAt)}>
                  {relativeTime(run.createdAt)}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
