import { useEffect, useMemo, useRef, useState } from "react";

import { absoluteTime } from "../lib/format";
import type { DagNode, DagNodeData } from "../lib/dag";
import type { LogLine, RunNode } from "../lib/types";

type Tab = "config" | "logs";

interface Props {
  node: DagNode;
  /** All nodes, for the dependency multi-select. */
  nodes: DagNode[];
  /** Edges of the current graph, target → sources. */
  edges: { source: string; target: string }[];
  /** Execution state for this node when a run is selected. */
  runNode: RunNode | null;
  /** Live log lines for this execution. */
  logs: LogLine[];
  readOnly: boolean;
  onChange: (nodeId: string, patch: Partial<DagNodeData>) => void;
  onAddDependency: (nodeId: string, dependsOnId: string) => void;
  onRemoveDependency: (nodeId: string, dependsOnId: string) => void;
  onDelete: (nodeId: string) => void;
  onClose: () => void;
}

export function Inspector(props: Props) {
  const { node, runNode, onClose } = props;
  const [tab, setTab] = useState<Tab>("config");

  // Escape closes the drawer (handled globally too; local catch keeps it responsive).
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") onClose();
    };
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, [onClose]);

  return (
    <aside className="inspector" aria-label={`Job inspector: ${node.data.taskKey}`}>
      <div className="inspector-head">
        <div className="grow">
          <div className="inspector-kicker">Job</div>
          <div className="inspector-title">
            <span
              className={`status-dot ${runNode?.status ?? "Blocked"}`}
              aria-hidden="true"
            />
            {node.data.taskKey}
          </div>
        </div>
        {runNode ? (
          <span className={`chip ${runNode.status}`}>{runNode.status}</span>
        ) : null}
        <button
          type="button"
          className="btn btn-ghost btn-icon"
          onClick={onClose}
          aria-label="Close inspector"
          title="Close (Esc)"
        >
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
            <path d="M18 6 6 18M6 6l12 12" />
          </svg>
        </button>
      </div>

      <div className="inspector-tabs" role="tablist">
        <button
          type="button"
          role="tab"
          aria-selected={tab === "config"}
          className={tab === "config" ? "is-active" : ""}
          onClick={() => setTab("config")}
        >
          Config
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={tab === "logs"}
          className={tab === "logs" ? "is-active" : ""}
          onClick={() => setTab("logs")}
        >
          Logs &amp; Execution
        </button>
      </div>

      {tab === "config" ? (
        <ConfigTab {...props} />
      ) : (
        <LogsTab {...props} />
      )}
    </aside>
  );
}

/* ------------------------------------------------------------------ config */

function ConfigTab({
  node,
  nodes,
  edges,
  readOnly,
  onChange,
  onAddDependency,
  onRemoveDependency,
  onDelete,
}: Props) {
  const [payloadDraft, setPayloadDraft] = useState(node.data.payload);
  const [payloadError, setPayloadError] = useState<string | null>(null);

  // Re-sync when a different node is selected.
  useEffect(() => {
    setPayloadDraft(node.data.payload);
    setPayloadError(null);
  }, [node.id, node.data.payload]);

  const commitPayload = (text: string) => {
    setPayloadDraft(text);
    try {
      const parsed: unknown = JSON.parse(text);
      if (typeof parsed !== "object" || parsed === null || Array.isArray(parsed)) {
        setPayloadError("Payload must be a JSON object.");
        return;
      }
      setPayloadError(null);
      onChange(node.id, { payload: text });
    } catch {
      setPayloadError("Payload must be valid JSON.");
    }
  };

  const upstreamIds = useMemo(
    () => edges.filter(edge => edge.target === node.id).map(edge => edge.source),
    [edges, node.id],
  );
  const upstream = new Set(upstreamIds);
  const candidates = nodes.filter(other => other.id !== node.id);

  return (
    <div className="inspector-body">
      <div className="field">
        <label htmlFor="insp-key">TaskKey</label>
        <input
          id="insp-key"
          className="input mono"
          value={node.data.taskKey}
          disabled={readOnly}
          spellCheck={false}
          onChange={event => onChange(node.id, { taskKey: event.target.value })}
        />
        <span className="field-hint">Lowercase slug: letters, digits, dot, dash, underscore.</span>
      </div>

      <div className="field">
        <label htmlFor="insp-payload">Command payload</label>
        <textarea
          id="insp-payload"
          className="textarea"
          value={payloadDraft}
          disabled={readOnly}
          spellCheck={false}
          rows={7}
          onChange={event => commitPayload(event.target.value)}
        />
        {payloadError ? <span className="field-hint" style={{ color: "#fca5a5" }}>{payloadError}</span> : null}
      </div>

      <div className="row-2">
        <div className="field">
          <label htmlFor="insp-retries">Max Retries</label>
          <input
            id="insp-retries"
            className="input mono"
            type="number"
            min={0}
            max={50}
            disabled={readOnly}
            value={node.data.maxRetries}
            onChange={event =>
              onChange(node.id, { maxRetries: clampInt(event.target.value, 0, 50) })
            }
          />
        </div>
        <div className="field">
          <label htmlFor="insp-timeout">Timeout (s)</label>
          <input
            id="insp-timeout"
            className="input mono"
            type="number"
            min={1}
            max={86400}
            disabled={readOnly}
            value={node.data.timeoutSeconds}
            onChange={event =>
              onChange(node.id, { timeoutSeconds: clampInt(event.target.value, 1, 86400) })
            }
          />
        </div>
      </div>

      <div className="field">
        <label>Upstream dependencies</label>
        <div className="dep-list">
          {upstreamIds.length === 0 ? (
            <span className="field-hint">No dependencies — this job runs first.</span>
          ) : (
            upstreamIds.map(id => {
              const source = nodes.find(other => other.id === id);
              return (
                <span key={id} className="dep-tag">
                  {source?.data.taskKey ?? id.slice(0, 8)}
                  {!readOnly ? (
                    <button
                      type="button"
                      aria-label={`Remove dependency on ${source?.data.taskKey ?? id}`}
                      onClick={() => onRemoveDependency(node.id, id)}
                    >
                      ×
                    </button>
                  ) : null}
                </span>
              );
            })
          )}
        </div>
      </div>

      {!readOnly && candidates.length > 0 ? (
        <div className="field">
          <label htmlFor="insp-add-dep">Add dependency</label>
          <select
            id="insp-add-dep"
            className="select"
            value=""
            onChange={event => {
              const id = event.target.value;
              if (id) onAddDependency(node.id, id);
              event.target.value = "";
            }}
          >
            <option value="">Choose an upstream job…</option>
            {candidates
              .filter(other => !upstream.has(other.id))
              .map(other => (
                <option key={other.id} value={other.id}>
                  {other.data.taskKey}
                </option>
              ))}
          </select>
        </div>
      ) : null}

      {!readOnly ? (
        <div className="inspector-foot" style={{ borderTop: "none", padding: "4px 0 0" }}>
          <button type="button" className="btn btn-danger" onClick={() => onDelete(node.id)}>
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
              <path d="M3 6h18M8 6V4h8v2M19 6l-1 14H6L5 6" />
            </svg>
            Delete job
          </button>
        </div>
      ) : null}
    </div>
  );
}

/* -------------------------------------------------------------------- logs */

function LogsTab({ node, runNode, logs, readOnly }: Props) {
  const [autoScroll, setAutoScroll] = useState(true);
  const [copied, setCopied] = useState(false);
  const bodyRef = useRef<HTMLDivElement>(null);

  const visible = useMemo(
    () => (runNode ? logs.filter(line => line.taskKey === null || line.taskKey === node.data.taskKey) : []),
    [logs, node.data.taskKey, runNode],
  );

  useEffect(() => {
    if (!autoScroll) return;
    const el = bodyRef.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, [visible.length, autoScroll]);

  const copy = async () => {
    const text = visible.map(line => line.text).join("\n");
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 1600);
    } catch {
      /* clipboard unavailable */
    }
  };

  return (
    <div className="inspector-body" style={{ gap: 12 }}>
      <div>
        <div className="section-label">Execution</div>
        {runNode ? (
          <dl className="kv">
            <dt>Assigned worker</dt>
            <dd className={runNode.assignedWorkerId ? "" : "empty"}>
              {runNode.assignedWorkerId ?? "—"}
            </dd>
            <dt>Lease expires</dt>
            <dd className={runNode.leaseExpiresAt ? "" : "empty"}>
              {runNode.leaseExpiresAt ? absoluteTime(runNode.leaseExpiresAt) : "—"}
            </dd>
            <dt>Attempt</dt>
            <dd>
              {Math.max(1, runNode.attemptCount)}/{runNode.maxRetries + 1}
            </dd>
            <dt>Started</dt>
            <dd className={runNode.startedAt ? "" : "empty"}>
              {runNode.startedAt ? absoluteTime(runNode.startedAt) : "—"}
            </dd>
            <dt>Completed</dt>
            <dd className={runNode.completedAt ? "" : "empty"}>
              {runNode.completedAt ? absoluteTime(runNode.completedAt) : "—"}
            </dd>
            {runNode.lastError ? (
              <>
                <dt>Last error</dt>
                <dd style={{ color: "#fca5a5" }}>{runNode.lastError}</dd>
              </>
            ) : null}
          </dl>
        ) : (
          <p className="field-hint">
            {readOnly
              ? "Select a run to see execution details."
              : "Execution details appear once this workflow has run."}
          </p>
        )}
      </div>

      <div className="terminal">
        <div className="terminal-bar">
          <span className="status-dot" aria-hidden="true" />
          <span className="mono">stdout</span>
          <span className="grow" />
          <button
            type="button"
            className="btn btn-ghost"
            style={{ height: 22, fontSize: 11 }}
            onClick={() => setAutoScroll(value => !value)}
            aria-pressed={autoScroll}
          >
            auto-scroll {autoScroll ? "on" : "off"}
          </button>
          <button
            type="button"
            className="btn btn-ghost"
            style={{ height: 22, fontSize: 11 }}
            onClick={copy}
            disabled={visible.length === 0}
          >
            {copied ? "copied" : "copy"}
          </button>
        </div>
        <div className="terminal-body" ref={bodyRef}>
          {visible.length === 0 ? (
            <div className="log-empty">No log output for this job yet.</div>
          ) : (
            visible.map(line => (
              <div key={line.id} className={`log-line ${line.kind}`.trim()}>
                <span className="stamp">{line.stamp}</span>
                <span>{line.text}</span>
              </div>
            ))
          )}
        </div>
      </div>
    </div>
  );
}

function clampInt(raw: string, min: number, max: number): number {
  const parsed = Number.parseInt(raw, 10);
  if (Number.isNaN(parsed)) return min;
  return Math.min(max, Math.max(min, parsed));
}
