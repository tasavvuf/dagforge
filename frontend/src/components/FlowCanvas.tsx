import {
  Background,
  BackgroundVariant,
  ReactFlow,
  ReactFlowProvider,
  useReactFlow,
  type Connection,
  type Edge,
  type OnEdgesChange,
  type OnNodesChange,
} from "@xyflow/react";
import { useCallback } from "react";

import type { DagNode, GraphValidation } from "../lib/dag";
import { nodeTypes } from "./DagNode";

interface Props {
  nodes: DagNode[];
  edges: Edge[];
  validation: GraphValidation;
  /** Disables graph mutations while keeping the canvas interactive. */
  readOnly: boolean;
  onNodesChange: OnNodesChange<DagNode>;
  onEdgesChange: OnEdgesChange;
  onConnect: (connection: Connection) => void;
  onSelectNode: (nodeId: string | null) => void;
  onAddJob: () => void;
  onAutoLayout: () => void;
  onValidate: () => void;
}

const LEGEND: Array<{ status: string; label: string }> = [
  { status: "Blocked", label: "blocked" },
  { status: "Ready", label: "ready" },
  { status: "Running", label: "running" },
  { status: "Succeeded", label: "succeeded" },
  { status: "Failed", label: "failed" },
  { status: "Skipped", label: "skipped" },
];

export function FlowCanvas(props: Props) {
  return (
    <ReactFlowProvider>
      <Canvas {...props} />
    </ReactFlowProvider>
  );
}

function Canvas({
  nodes,
  edges,
  validation,
  readOnly,
  onNodesChange,
  onEdgesChange,
  onConnect,
  onSelectNode,
  onAddJob,
  onAutoLayout,
  onValidate,
}: Props) {
  const { fitView } = useReactFlow();

  const handleValidateClick = useCallback(() => onValidate(), [onValidate]);

  const issueNodes = new Set(validation.issues.flatMap(issue => issue.nodeIds));

  return (
    <div className="canvas-wrap">
      <ReactFlow
        nodes={nodes.map(node =>
          issueNodes.has(node.id) && !readOnly
            ? { ...node, className: "has-issue" }
            : node,
        )}
        edges={edges}
        nodeTypes={nodeTypes}
        onNodesChange={onNodesChange}
        onEdgesChange={onEdgesChange}
        onConnect={onConnect}
        onNodeClick={(_, node) => onSelectNode(node.id)}
        onPaneClick={() => onSelectNode(null)}
        fitView
        fitViewOptions={{ padding: "10%", maxZoom: 1 }}
        minZoom={0.15}
        maxZoom={1.75}
        nodesDraggable={!readOnly}
        nodesConnectable={!readOnly}
        elementsSelectable
        deleteKeyCode={readOnly ? null : ["Backspace", "Delete"]}
        proOptions={{ hideAttribution: true }}
        defaultEdgeOptions={{ type: "smoothstep" }}
        forceColorMode="dark"
        aria-label="Workflow DAG canvas"
      >
        <Background variant={BackgroundVariant.Dots} gap={22} size={1} color="#222222" />
      </ReactFlow>

      {nodes.length > 0 ? (
        <div className="legend" aria-hidden="true">
          {LEGEND.map(entry => (
            <span key={entry.status} className="legend-row">
              <span className={`status-dot ${entry.status}`} />
              {entry.label}
            </span>
          ))}
        </div>
      ) : null}

      <div className="toolbar" role="toolbar" aria-label="Canvas actions">
        <button type="button" onClick={onAddJob} disabled={readOnly} title="Add a job node">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
            <path d="M12 5v14M5 12h14" />
          </svg>
          <span>Add Job</span>
        </button>

        <button type="button" onClick={onAutoLayout} disabled={readOnly} title="Re-run auto-layout">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
            <rect x="3" y="4" width="6" height="6" rx="1" />
            <rect x="15" y="14" width="6" height="6" rx="1" />
            <path d="M9 7h4a2 2 0 0 1 2 2v8" />
          </svg>
          <span>Auto-Layout</span>
        </button>

        <button
          type="button"
          onClick={() => fitView({ padding: "10%", maxZoom: 1, duration: 320 })}
          title="Fit the graph to the viewport"
        >
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
            <path d="M4 9V5a1 1 0 0 1 1-1h4M20 9V5a1 1 0 0 0-1-1h-4M4 15v4a1 1 0 0 0 1 1h4M20 15v4a1 1 0 0 1-1 1h-4" />
          </svg>
          <span>Fit View</span>
        </button>

        <span className="divider" aria-hidden="true" />

        <button
          type="button"
          onClick={handleValidateClick}
          className={`validation ${validation.ok ? "ok" : "bad"}`}
          title="Check the graph for cycles, duplicate keys and invalid payloads"
        >
          <span className={`status-dot ${validation.ok ? "Succeeded" : "Failed"}`} />
          {validation.ok
            ? "valid"
            : `${validation.issues.length} issue${validation.issues.length === 1 ? "" : "s"}`}
        </button>
      </div>
    </div>
  );
}
