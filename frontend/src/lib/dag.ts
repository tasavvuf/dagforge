import dagre from "dagre";
import type { Edge, Node } from "@xyflow/react";

import { isPersistedId } from "./format";
import type { JobDraftPayload, JobStatus, WorkflowDefinition, WorkflowDraftPayload } from "./types";

/** Layout footprint of a DAG node; kept in sync with `.dag-node` in styles.css. */
export const NODE_WIDTH = 240;
export const NODE_HEIGHT = 84;

/** Data carried by every canvas node. */
export type DagNodeData = {
  taskKey: string;
  /** Command payload serialized as JSON text so the inspector can edit it. */
  payload: string;
  maxRetries: number;
  timeoutSeconds: number;
  /** Live or historical execution state, present when a run is selected. */
  run?: NodeRunState;
};

/** Per-node execution state projected onto the canvas by a selected run. */
export type NodeRunState = {
  status: JobStatus;
  attemptCount: number;
  maxRetries: number;
  assignedWorkerId: string | null;
  durationMs: number | null;
  lastError: string | null;
};

export type DagNode = Node<DagNodeData>;

const TASK_KEY_PATTERN = /^[a-z0-9](?:[a-z0-9._-]{0,126}[a-z0-9])?$/;
const MAX_RETRIES = 50;
const MIN_TIMEOUT = 1;
const MAX_TIMEOUT = 86_400;

/* ------------------------------------------------------------------ graph */

/** Builds React Flow nodes and edges from a persisted definition. */
export function definitionToGraph(definition: WorkflowDefinition): {
  nodes: DagNode[];
  edges: Edge[];
} {
  const nodes: DagNode[] = definition.jobs.map(job => ({
    id: job.id,
    type: "dag",
    position: { x: 0, y: 0 },
    data: {
      taskKey: job.taskKey,
      payload: JSON.stringify(job.commandPayload ?? {}, null, 2),
      maxRetries: job.maxRetries,
      timeoutSeconds: job.timeoutSeconds,
    },
  }));

  const idByKey = new Map(definition.jobs.map(job => [job.taskKey, job.id]));
  const edges: Edge[] = [];

  for (const job of definition.jobs) {
    for (const parent of job.dependsOn) {
      const source = idByKey.get(parent);
      if (source && source !== job.id) {
        edges.push(makeEdge(source, job.id));
      }
    }
  }

  return { nodes: layoutNodes(nodes, edges), edges };
}

/** An empty canvas with a single starter node, used by the new-workflow flow. */
export function blankGraph(): { nodes: DagNode[]; edges: Edge[] } {
  return {
    nodes: [
      {
        id: newId(),
        type: "dag",
        position: { x: 80, y: 120 },
        data: {
          taskKey: "build",
          payload: JSON.stringify(
            { type: "shell", command: "echo hello", duration_seconds: 2 },
            null,
            2,
          ),
          maxRetries: 0,
          timeoutSeconds: 120,
        },
      },
    ],
    edges: [],
  };
}

export function makeEdge(source: string, target: string): Edge {
  return { id: `${source}_${target}`, source, target };
}

/** Fresh identifier for a node that has not been persisted yet. */
export function newId(): string {
  if (typeof crypto !== "undefined" && "randomUUID" in crypto) {
    return `new-${crypto.randomUUID()}`;
  }
  return `new-${Math.random().toString(36).slice(2)}${Date.now().toString(36)}`;
}

/* ----------------------------------------------------------------- layout */

/** One-click auto-layout using dagre's left-to-right ranking. */
export function layoutNodes(nodes: DagNode[], edges: Edge[]): DagNode[] {
  if (!nodes.length) return nodes;

  const graph = new dagre.graphlib.Graph();
  graph.setDefaultEdgeLabel(() => ({}));
  graph.setGraph({
    rankdir: "LR",
    nodesep: 46,
    ranksep: 78,
    marginx: 28,
    marginy: 28,
  });

  for (const node of nodes) {
    graph.setNode(node.id, { width: NODE_WIDTH, height: NODE_HEIGHT });
  }

  for (const edge of edges) {
    if (edge.source !== edge.target && graph.hasNode(edge.source) && graph.hasNode(edge.target)) {
      graph.setEdge(edge.source, edge.target);
    }
  }

  try {
    dagre.layout(graph);
  } catch {
    return nodes;
  }

  return nodes.map(node => {
    const position = graph.node(node.id);
    return position
      ? {
          ...node,
          position: {
            x: Math.round(position.x - NODE_WIDTH / 2),
            y: Math.round(position.y - NODE_HEIGHT / 2),
          },
        }
      : node;
  });
}

/* ------------------------------------------------------------- validation */

export type GraphIssue = { nodeIds: string[]; message: string };

export type GraphValidation = {
  ok: boolean;
  issues: GraphIssue[];
  /** Node ids forming a cycle, when one exists. */
  cycle: string[] | null;
};

/** Validates the canvas the way the server will, before any request is sent. */
export function validateGraph(nodes: DagNode[], edges: Edge[]): GraphValidation {
  const issues: GraphIssue[] = [];

  if (!nodes.length) {
    issues.push({ nodeIds: [], message: "Add at least one job to the graph." });
  }

  const seen = new Map<string, string>();
  for (const node of nodes) {
    const key = node.data.taskKey?.trim() ?? "";
    if (!key) {
      issues.push({ nodeIds: [node.id], message: "Every job needs a task key." });
      continue;
    }
    if (!TASK_KEY_PATTERN.test(key)) {
      issues.push({
        nodeIds: [node.id],
        message: `"${key}" is not a valid task key (lowercase letters, digits, dot, dash, underscore).`,
      });
    }
    const existing = seen.get(key.toLowerCase());
    if (existing) {
      issues.push({ nodeIds: [node.id, existing], message: `Duplicate task key "${key}".` });
    }
    seen.set(key.toLowerCase(), node.id);

    if (!isValidPayloadObject(node.data.payload)) {
      issues.push({
        nodeIds: [node.id],
        message: `"${key}" has a command payload that is not a JSON object.`,
      });
    }

    if (
      !Number.isInteger(node.data.maxRetries) ||
      node.data.maxRetries < 0 ||
      node.data.maxRetries > MAX_RETRIES
    ) {
      issues.push({
        nodeIds: [node.id],
        message: `"${key}" retries must be between 0 and ${MAX_RETRIES}.`,
      });
    }

    if (
      !Number.isInteger(node.data.timeoutSeconds) ||
      node.data.timeoutSeconds < MIN_TIMEOUT ||
      node.data.timeoutSeconds > MAX_TIMEOUT
    ) {
      issues.push({
        nodeIds: [node.id],
        message: `"${key}" timeout must be between ${MIN_TIMEOUT} and ${MAX_TIMEOUT} seconds.`,
      });
    }
  }

  const ids = new Set(nodes.map(node => node.id));
  for (const edge of edges) {
    if (!ids.has(edge.source) || !ids.has(edge.target)) {
      issues.push({ nodeIds: [edge.source, edge.target], message: "An edge points at a removed job." });
    }
  }

  const cycle = findCycle(nodes, edges);
  if (cycle) {
    issues.push({
      nodeIds: cycle,
      message: `Cycle detected: ${cycle.map(nodeId => taskKeyOf(nodes, nodeId)).join(" → ")}`,
    });
  }

  return { ok: issues.length === 0, issues, cycle };
}

export function isValidPayloadObject(text: string): boolean {
  try {
    const parsed: unknown = JSON.parse(text);
    return typeof parsed === "object" && parsed !== null && !Array.isArray(parsed);
  } catch {
    return false;
  }
}

export function parsePayload(text: string): Record<string, unknown> {
  try {
    const parsed: unknown = JSON.parse(text);
    if (typeof parsed === "object" && parsed !== null && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>;
    }
  } catch {
    /* fall through to the server-side error message */
  }
  return { raw: text };
}

function taskKeyOf(nodes: DagNode[], id: string): string {
  return nodes.find(node => node.id === id)?.data.taskKey ?? id.slice(0, 8);
}

/** Depth-first search returning the node ids of the first cycle, or null. */
export function findCycle(nodes: DagNode[], edges: Edge[]): string[] | null {
  const adjacency = new Map<string, string[]>();
  for (const node of nodes) adjacency.set(node.id, []);
  for (const edge of edges) {
    if (edge.source === edge.target) return [edge.source, edge.target];
    adjacency.get(edge.source)?.push(edge.target);
  }

  const visiting = new Set<string>();
  const done = new Set<string>();
  const path: string[] = [];

  const visit = (id: string): string[] | null => {
    visiting.add(id);
    path.push(id);

    for (const next of adjacency.get(id) ?? []) {
      if (visiting.has(next)) {
        return [...path.slice(path.indexOf(next)), next];
      }
      if (!done.has(next)) {
        const found = visit(next);
        if (found) return found;
      }
    }

    path.pop();
    visiting.delete(id);
    done.add(id);
    return null;
  };

  for (const node of nodes) {
    if (!done.has(node.id)) {
      const found = visit(node.id);
      if (found) return found;
    }
  }

  return null;
}

/**
 * Cycle that adding `source → target` would introduce, expressed in node ids
 * (target … source) or null when the connection is safe.
 */
export function cycleFromConnection(
  nodes: DagNode[],
  edges: Edge[],
  source: string,
  target: string,
): string[] | null {
  if (source === target) return [source, target];

  // target reaches source already → source → target closes the loop.
  const adjacency = new Map<string, string[]>();
  for (const node of nodes) adjacency.set(node.id, []);
  for (const edge of edges) adjacency.get(edge.source)?.push(edge.target);

  const seen = new Set<string>([target]);
  const queue = [target];
  const parent = new Map<string, string | null>([[target, null]]);

  while (queue.length) {
    const current = queue.shift()!;
    if (current === source) {
      const chain: string[] = [];
      for (let step: string | null = current; step !== null; step = parent.get(step) ?? null) {
        chain.push(step);
      }
      chain.reverse();
      return [...chain, source];
    }
    for (const next of adjacency.get(current) ?? []) {
      if (!seen.has(next)) {
        seen.add(next);
        parent.set(next, current);
        queue.push(next);
      }
    }
  }

  return null;
}

/* ------------------------------------------------------------- conversion */

/** Serialises the canvas into the body accepted by POST/PUT /api/workflows. */
export function graphToDraft(
  name: string,
  cronSchedule: string | null,
  nodes: DagNode[],
  edges: Edge[],
): WorkflowDraftPayload {
  const byId = new Map(nodes.map(node => [node.id, node]));

  const jobs: JobDraftPayload[] = nodes.map(node => ({
    ...(isPersistedId(node.id) ? { id: node.id } : {}),
    taskKey: node.data.taskKey.trim(),
    commandPayload: parsePayload(node.data.payload),
    maxRetries: node.data.maxRetries,
    timeoutSeconds: node.data.timeoutSeconds,
    dependsOn: edges
      .filter(edge => edge.target === node.id)
      .map(edge => byId.get(edge.source)?.data.taskKey.trim())
      .filter((key): key is string => Boolean(key)),
  }));

  const trimmedCron = cronSchedule?.trim();
  return {
    name: name.trim(),
    cronSchedule: trimmedCron ? trimmedCron : null,
    jobs,
  };
}
