import { Handle, Position, useEdges, type NodeProps } from "@xyflow/react";

import type { DagNode } from "../lib/dag";
import { commandPreview, formatDuration, truncate } from "../lib/format";

/**
 * The 240px canvas card: status dot and task key, a monospace command preview,
 * and a footer that swaps between the leased worker and the dependency count.
 */
export function DagNode({ id, data, selected }: NodeProps<DagNode>) {
  const edges = useEdges();
  const dependencyCount = edges.filter(edge => edge.target === id).length;

  const run = data.run;
  const status = run?.status;
  const leased = status === "Leased" || status === "Running";

  let badge: { text: string; tone: string } | null = null;
  if (run) {
    if (run.durationMs !== null && !leased) {
      badge = {
        text: formatDuration(run.durationMs),
        tone: run.status === "Failed" ? "failed" : run.status === "Succeeded" ? "succeeded" : "",
      };
    } else if (run.attemptCount > 1 || run.maxRetries > 0) {
      badge = {
        text: `${Math.max(1, run.attemptCount)}/${run.maxRetries + 1}`,
        tone: leased ? "running" : run.status === "Failed" ? "failed" : "",
      };
    }
  }

  const classes = [
    "dag-node",
    selected ? "is-selected" : "",
    run?.status === "Failed" ? "is-invalid" : "",
  ]
    .filter(Boolean)
    .join(" ");

  return (
    <div className={classes} data-status={status ?? "idle"}>
      <Handle type="target" position={Position.Left} />

      <div className="dag-node-head">
        <span
          className={`status-dot${status ? ` ${status}` : ""}`}
          aria-hidden="true"
          title={status ?? "not run"}
        />
        <span className="dag-node-key" title={data.taskKey}>
          {data.taskKey}
        </span>
        {badge ? (
          <span className={`dag-node-badge ${badge.tone}`.trim()}>{badge.text}</span>
        ) : null}
      </div>

      <div className="dag-node-cmd" title={commandPreview(safePayload(data.payload))}>
        {truncate(commandPreview(safePayload(data.payload)))}
      </div>

      <div className="dag-node-foot">
        {leased && run?.assignedWorkerId ? (
          <span className="worker" title={`Leased by ${run.assignedWorkerId}`}>
            {run.assignedWorkerId}
          </span>
        ) : (
          <span>
            {dependencyCount} {dependencyCount === 1 ? "dep" : "deps"}
          </span>
        )}
        <span>{data.timeoutSeconds}s</span>
      </div>

      <Handle type="source" position={Position.Right} />
    </div>
  );
}

function safePayload(payload: string): Record<string, unknown> {
  try {
    const parsed: unknown = JSON.parse(payload);
    if (typeof parsed === "object" && parsed !== null && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>;
    }
  } catch {
    /* show something useful even for a half-typed payload */
  }
  return { type: "invalid", command: payload };
}

export const nodeTypes = { dag: DagNode };
