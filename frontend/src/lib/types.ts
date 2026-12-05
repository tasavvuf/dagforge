/** Wire types for the Dagforge REST control plane (camelCase JSON). */

export type JobStatus =
  | "Blocked"
  | "Ready"
  | "Leased"
  | "Running"
  | "Succeeded"
  | "Failed"
  | "Skipped";

export type RunStatus = JobStatus | "Pending" | "Cancelled";

export interface WorkflowSummary {
  id: string;
  name: string;
  cronSchedule: string | null;
  createdAt: string;
  jobCount: number;
}

export interface JobDefinition {
  id: string;
  taskKey: string;
  commandPayload: Record<string, unknown>;
  maxRetries: number;
  timeoutSeconds: number;
  dependsOn: string[];
}

export interface WorkflowDefinition {
  id: string;
  name: string;
  cronSchedule: string | null;
  createdAt: string;
  jobs: JobDefinition[];
}

export interface RunSummary {
  runId: string;
  workflowDefinitionId: string;
  workflowName: string;
  status: RunStatus;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  total: number;
  succeeded: number;
  failed: number;
  running: number;
}

export interface RunNode {
  executionId: string;
  jobDefinitionId: string;
  taskKey: string;
  status: JobStatus;
  attemptCount: number;
  maxRetries: number;
  assignedWorkerId: string | null;
  leaseExpiresAt: string | null;
  lastError: string | null;
  startedAt: string | null;
  completedAt: string | null;
  logs: string | null;
}

export interface RunEdge {
  from: string;
  to: string;
}

export interface RunCounts {
  total: number;
  blocked: number;
  ready: number;
  leased: number;
  running: number;
  succeeded: number;
  failed: number;
  skipped: number;
}

export interface RunDetail {
  runId: string;
  workflowDefinitionId: string;
  workflowName: string;
  status: RunStatus;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  nodes: RunNode[];
  edges: RunEdge[];
  counts: RunCounts;
}

export interface CurrentUser {
  id: string;
  email: string | null;
  name: string | null;
}

/** Body of POST/PUT /api/workflows. */
export interface WorkflowDraftPayload {
  name: string;
  cronSchedule: string | null;
  jobs: JobDraftPayload[];
}

/** One rendered line of the execution terminal. */
export interface LogLine {
  id: number;
  /** Execution the line belongs to, when known. */
  executionId?: string;
  /** Wall-clock stamp shown in the gutter. */
  stamp: string;
  /** Task key the line belongs to, when known. */
  taskKey: string | null;
  text: string;
  kind: "" | "stderr" | "success" | "failure" | "system";
}

export interface JobDraftPayload {
  /** Server id of the job being edited; omitted when the node is new. */
  id?: string;
  taskKey: string;
  commandPayload: Record<string, unknown>;
  maxRetries: number;
  timeoutSeconds: number;
  dependsOn: string[];
}

/** Statuses after which a run can no longer change. */
export const TERMINAL_RUN_STATUSES: ReadonlySet<RunStatus> = new Set([
  "Succeeded",
  "Failed",
  "Cancelled",
]);
