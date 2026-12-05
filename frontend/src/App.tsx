import {
  addEdge,
  type Connection,
  type Edge,
  type EdgeChangeset,
  type NodeChangeset,
} from "@xyflow/react";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";

import { FlowCanvas } from "./components/FlowCanvas";
import { Inspector } from "./components/Inspector";
import { Login } from "./components/Login";
import { RunHistory } from "./components/RunHistory";
import { TopBar } from "./components/TopBar";
import { apiJson, ApiError } from "./lib/api";
import { useAuth } from "./lib/auth";
import {
  blankGraph,
  cycleFromConnection,
  definitionToGraph,
  graphToDraft,
  layoutNodes,
  makeEdge,
  newId,
  validateGraph,
  type DagNode,
  type DagNodeData,
  type NodeRunState,
} from "./lib/dag";
import { durationMs } from "./lib/format";
import { useExecutionHub, type HubStatus } from "./lib/signalr";
import { useToast } from "./lib/toast";
import {
  TERMINAL_RUN_STATUSES,
  type LogLine,
  type RunDetail,
  type RunSummary,
  type WorkflowDefinition,
  type WorkflowSummary,
} from "./lib/types";

type View = "editor" | "history";

const SELECTED_KEY = "dagforge.selectedWorkflow";
const MAX_LOG_LINES = 5000;

export default function App() {
  const { status, signIn, signUp } = useAuth();

  if (status === "loading") {
    return (
      <div className="auth">
        <div className="empty-state" style={{ height: "auto" }}>
          <span className="conn connecting">
            <span className="dot" aria-hidden="true" />
            connecting to Dagforge
          </span>
        </div>
      </div>
    );
  }

  if (status === "anon") {
    return <Login onSignIn={signIn} onSignUp={signUp} />;
  }

  return <Dashboard />;
}

function Dashboard() {
  const { user, getToken, signOut, expire } = useAuth();
  const { toast } = useToast();

  /* -------------------------------------------------------------- catalog */
  const [workflows, setWorkflows] = useState<WorkflowSummary[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [loading, setLoading] = useState(true);

  /* --------------------------------------------------------------- editor */
  const [nodes, setNodes] = useState<DagNode[]>([]);
  const [edges, setEdges] = useState<Edge[]>([]);
  const [name, setName] = useState("");
  const [cron, setCron] = useState<string | null>(null);
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(null);
  const [flashEdges, setFlashEdges] = useState<ReadonlySet<string>>(new Set());

  /* ------------------------------------------------------------------ runs */
  const [view, setView] = useState<View>("editor");
  const [runs, setRuns] = useState<RunSummary[]>([]);
  const [activeRunId, setActiveRunId] = useState<string | null>(null);
  const [runDetail, setRunDetail] = useState<RunDetail | null>(null);
  const [running, setRunning] = useState(false);
  const [connection, setConnection] = useState<HubStatus>("offline");
  const [streamLines, setStreamLines] = useState<LogLine[]>([]);

  const logSeq = useRef(0);
  const seededRun = useRef<string | null>(null);
  const runDetailRef = useRef<RunDetail | null>(null);
  runDetailRef.current = runDetail;

  const fail = useCallback(
    (error: unknown, fallback: string) => {
      if (error instanceof ApiError && error.status === 401) {
        expire();
        return;
      }
      toast(error instanceof Error ? error.message : fallback, "error");
    },
    [expire, toast],
  );

  /* ------------------------------------------------------------- loaders */

  const loadWorkflows = useCallback(async (): Promise<WorkflowSummary[]> => {
    const list = await apiJson<WorkflowSummary[]>("/api/workflows", getToken);
    setWorkflows(list);
    return list;
  }, [getToken]);

  const loadRuns = useCallback(
    async (definitionId: string): Promise<RunSummary[]> => {
      const list = await apiJson<RunSummary[]>(
        `/api/workflows/${definitionId}/runs`,
        getToken,
      );
      setRuns(list);
      return list;
    },
    [getToken],
  );

  const loadRun = useCallback(
    async (runId: string): Promise<RunDetail | null> => {
      try {
        const detail = await apiJson<RunDetail>(`/api/runs/${runId}`, getToken);
        setRunDetail(detail);
        return detail;
      } catch (error) {
        if (error instanceof ApiError && error.status === 404) {
          return null;
        }
        throw error;
      }
    },
    [getToken],
  );

  const openWorkflow = useCallback(
    async (definitionId: string) => {
      setLoading(true);
      try {
        const definition = await apiJson<WorkflowDefinition>(
          `/api/workflows/${definitionId}`,
          getToken,
        );
        const graph = definitionToGraph(definition);
        setSelectedId(definition.id);
        setCreating(false);
        setNodes(graph.nodes);
        setEdges(graph.edges);
        setName(definition.name);
        setCron(definition.cronSchedule);
        setDirty(false);
        setSelectedNodeId(null);
        setView("editor");
        window.localStorage.setItem(SELECTED_KEY, definition.id);

        const list = await loadRuns(definition.id);
        const latest = list[0]?.runId ?? null;
        setActiveRunId(latest);
        setRunDetail(null);
        setStreamLines([]);
        seededRun.current = null;
        if (latest) {
          await loadRun(latest).catch(() => undefined);
        }
      } catch (error) {
        fail(error, "Could not load that workflow.");
      } finally {
        setLoading(false);
      }
    },
    [fail, getToken, loadRun, loadRuns],
  );

  // Initial catalog load.
  useEffect(() => {
    let cancelled = false;

    (async () => {
      try {
        const list = await loadWorkflows();
        if (cancelled) return;

        if (list.length === 0) {
          startNew();
          setLoading(false);
          return;
        }

        const remembered = window.localStorage.getItem(SELECTED_KEY);
        const target =
          list.find(workflow => workflow.id === remembered)?.id ?? list[0].id;
        await openWorkflow(target);
      } catch (error) {
        if (!cancelled) {
          fail(error, "Could not load your workflows.");
          setLoading(false);
        }
      }
    })();

    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  function startNew() {
    const graph = blankGraph();
    setSelectedId(null);
    setCreating(true);
    setNodes(graph.nodes);
    setEdges(graph.edges);
    setName("untitled-workflow");
    setCron(null);
    setDirty(true);
    setSelectedNodeId(null);
    setView("editor");
    setRuns([]);
    setActiveRunId(null);
    setRunDetail(null);
    setStreamLines([]);
    seededRun.current = null;
    window.localStorage.removeItem(SELECTED_KEY);
  }

  const selectWorkflow = (definitionId: string) => {
    if (definitionId === selectedId) return;
    if (dirty) {
      toast("Unsaved changes discarded.", "info");
    }
    void openWorkflow(definitionId);
  };

  /* ------------------------------------------------------- run projection */

  const runByNode = useMemo(() => {
    if (!runDetail) return null;
    const byId = new Map(runDetail.nodes.map(node => [node.jobDefinitionId, node]));
    const byKey = new Map(runDetail.nodes.map(node => [node.taskKey, node]));
    return { byId, byKey };
  }, [runDetail]);

  const statusOfNode = useCallback(
    (node: DagNode): NodeRunState | null => {
      if (!runByNode) return null;
      const node_ = runByNode.byId.get(node.id) ?? runByNode.byKey.get(node.data.taskKey);
      if (!node_) return null;
      return {
        status: node_.status,
        attemptCount: node_.attemptCount,
        maxRetries: node_.maxRetries,
        assignedWorkerId: node_.assignedWorkerId,
        durationMs: durationMs(node_.startedAt, node_.completedAt),
        lastError: node_.lastError,
      };
    },
    [runByNode],
  );

  const displayNodes = useMemo<DagNode[]>(
    () =>
      nodes.map(node => {
        const run = statusOfNode(node);
        if (!run) {
          if (!node.data.run) return node;
          return { ...node, data: { ...node.data, run: undefined } };
        }
        return { ...node, data: { ...node.data, run } };
      }),
    [nodes, statusOfNode],
  );

  const displayEdges = useMemo<Edge[]>(() => {
    return edges.map(edge => {
      const source = nodes.find(node => node.id === edge.source);
      const target = nodes.find(node => node.id === edge.target);
      const sourceStatus = source ? statusOfNode(source)?.status : undefined;
      const targetStatus = target ? statusOfNode(target)?.status : undefined;
      const live =
        sourceStatus === "Succeeded" &&
        (targetStatus === "Running" || targetStatus === "Leased");
      return {
        ...edge,
        animated: live,
        className: flashEdges.has(edge.id) ? "invalid" : edge.className,
      };
    });
  }, [edges, flashEdges, nodes, statusOfNode]);

  /* --------------------------------------------------------------- polling */

  const terminal = runDetail ? TERMINAL_RUN_STATUSES.has(runDetail.status) : false;

  useEffect(() => {
    if (!activeRunId) {
      setRunDetail(null);
      return;
    }

    let cancelled = false;
    let timer: number | null = null;

    const tick = async () => {
      try {
        const detail = await loadRun(activeRunId);
        if (cancelled) return;
        if (detail && TERMINAL_RUN_STATUSES.has(detail.status)) {
          if (timer !== null) {
            window.clearInterval(timer);
            timer = null;
          }
          // Refresh the history rows so the completed status sticks.
          void loadRuns(detail.workflowDefinitionId).catch(() => undefined);
        }
      } catch {
        /* keep the previous projection; the next tick retries */
      }
    };

    void tick();
    if (!terminal) {
      timer = window.setInterval(() => void tick(), 2000);
    }

    return () => {
      cancelled = true;
      if (timer !== null) window.clearInterval(timer);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [activeRunId]);

  // Seed the terminal from the persisted log text when a run is opened.
  useEffect(() => {
    if (!runDetail || !activeRunId) return;
    if (seededRun.current === activeRunId) return;
    seededRun.current = activeRunId;

    setStreamLines(current => {
      const covered = new Set(
        current.map(line => line.executionId).filter((id): id is string => Boolean(id)),
      );
      const seeded: LogLine[] = [];
      for (const node of runDetail.nodes) {
        if (covered.has(node.executionId) || !node.logs) continue;
        for (const text of node.logs.split("\n")) {
          if (!text.trim()) continue;
          seeded.push({
            id: logSeq.current++,
            executionId: node.executionId,
            stamp: "",
            taskKey: node.taskKey,
            text,
            kind: "",
          });
        }
      }
      return seeded.length ? [...seeded, ...current] : current;
    });
  }, [activeRunId, runDetail]);

  /* --------------------------------------------------------------- SignalR */

  const handleLog = useCallback(
    (event: {
      workflowRunId: string;
      jobExecutionId: string;
      content: string;
      isStderr: boolean;
    }) => {
      if (event.workflowRunId !== activeRunId) return;
      const detail = runDetailRef.current;
      const node = detail?.nodes.find(n => n.executionId === event.jobExecutionId);
      const stamp = new Date().toLocaleTimeString([], {
        hour12: false,
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
      });

      setStreamLines(current => {
        const next = [
          ...current,
          {
            id: logSeq.current++,
            executionId: event.jobExecutionId,
            stamp,
            taskKey: node?.taskKey ?? null,
            text: event.content,
            kind: event.isStderr ? ("stderr" as const) : ("" as const),
          },
        ];
        return next.length > MAX_LOG_LINES ? next.slice(next.length - MAX_LOG_LINES) : next;
      });
    },
    [activeRunId],
  );

  const handleJobCompleted = useCallback(
    (event: { workflowRunId: string }) => {
      if (event.workflowRunId !== activeRunId) return;
      void loadRun(event.workflowRunId).catch(() => undefined);
    },
    [activeRunId, loadRun],
  );

  useExecutionHub({
    getToken,
    enabled: true,
    runId: activeRunId,
    onLog: handleLog,
    onJobCompleted: handleJobCompleted,
    onStatus: setConnection,
  });

  /* --------------------------------------------------------------- actions */

  const markDirty = () => setDirty(true);

  const onNodesChange = useCallback(
    (changes: NodeChangeset<DagNode>) => {
      const removed = changes.getByType("remove");
      setNodes(current => {
        const next = changes.applyTo(current);
        if (removed.length > 0) {
          const alive = new Set(next.map(node => node.id));
          setEdges(currentEdges =>
            currentEdges.filter(edge => alive.has(edge.source) && alive.has(edge.target)),
          );
        }
        return next;
      });
      if (removed.length > 0) {
        markDirty();
        setSelectedNodeId(id =>
          id && removed.some(change => change.id === id) ? null : id,
        );
      }
    },
    [],
  );

  const onEdgesChange = useCallback((changes: EdgeChangeset) => {
    setEdges(current => changes.applyTo(current));
    if (changes.getByType("remove").length > 0) {
      markDirty();
    }
  }, []);

  const flash = useCallback((ids: string[]) => {
    setFlashEdges(new Set(ids));
    window.setTimeout(() => setFlashEdges(new Set()), 1600);
  }, []);

  const onConnect = useCallback(
    (connection: Connection) => {
      const { source, target } = connection;
      if (!source || !target) return;

      if (edges.some(edge => edge.source === source && edge.target === target)) {
        toast("Those jobs are already connected.", "info");
        return;
      }

      const cycle = cycleFromConnection(nodes, edges, source, target);
      if (cycle) {
        const path = cycle.map(id => nodes.find(node => node.id === id)?.data.taskKey ?? id);
        toast(`Cycle detected: ${path.join(" → ")}`, "error");
        const offending = cycle
          .slice(0, -1)
          .map((from, index) => `${from}_${cycle[index + 1]}`);
        flash(offending);
        return;
      }

      setEdges(current => addEdge(makeEdge(source, target), current));
      markDirty();
    },
    [edges, flash, nodes, toast],
  );

  const addJob = useCallback(() => {
    const taken = new Set(nodes.map(node => node.data.taskKey.toLowerCase()));
    let key = "job";
    let suffix = 1;
    while (taken.has(key)) {
      suffix += 1;
      key = `job-${suffix}`;
    }

    const x = nodes.length ? Math.max(...nodes.map(node => node.position.x)) + 320 : 80;
    const y = nodes.length ? Math.min(...nodes.map(node => node.position.y)) : 120;

    const node: DagNode = {
      id: newId(),
      type: "dag",
      position: { x, y },
      data: {
        taskKey: key,
        payload: JSON.stringify({ type: "shell", command: "echo hello", duration_seconds: 2 }, null, 2),
        maxRetries: 0,
        timeoutSeconds: 120,
      },
    };

    setNodes(current => [...current, node]);
    setSelectedNodeId(node.id);
    markDirty();
  }, [nodes]);

  const autoLayout = useCallback(() => {
    setNodes(current => layoutNodes(current, edges));
    markDirty();
  }, [edges]);

  const updateNode = useCallback((nodeId: string, patch: Partial<DagNodeData>) => {
    setNodes(current =>
      current.map(node =>
        node.id === nodeId ? { ...node, data: { ...node.data, ...patch } } : node,
      ),
    );
    markDirty();
  }, []);

  const deleteNode = useCallback(
    (nodeId: string) => {
      setNodes(current => current.filter(node => node.id !== nodeId));
      setEdges(current =>
        current.filter(edge => edge.source !== nodeId && edge.target !== nodeId),
      );
      setSelectedNodeId(null);
      markDirty();
    },
    [],
  );

  const addDependency = useCallback(
    (nodeId: string, dependsOnId: string) => {
      if (nodeId === dependsOnId) return;
      if (edges.some(edge => edge.source === dependsOnId && edge.target === nodeId)) {
        toast("That dependency already exists.", "info");
        return;
      }

      const cycle = cycleFromConnection(nodes, edges, dependsOnId, nodeId);
      if (cycle) {
        const path = cycle.map(id => nodes.find(node => node.id === id)?.data.taskKey ?? id);
        toast(`Cycle detected: ${path.join(" → ")}`, "error");
        flash(cycle.slice(0, -1).map((from, index) => `${from}_${cycle[index + 1]}`));
        return;
      }

      setEdges(current => addEdge(makeEdge(dependsOnId, nodeId), current));
      markDirty();
    },
    [edges, flash, nodes, toast],
  );

  const removeDependency = useCallback((nodeId: string, dependsOnId: string) => {
    setEdges(current =>
      current.filter(edge => !(edge.source === dependsOnId && edge.target === nodeId)),
    );
    markDirty();
  }, []);

  const validate = useCallback(() => {
    const result = validateGraph(nodes, edges);
    if (result.ok) {
      toast(`Graph is valid — ${nodes.length} jobs, ${edges.length} edges.`, "success");
      return;
    }
    const [first, ...rest] = result.issues;
    const suffix = rest.length ? ` (+${rest.length} more)` : "";
    toast(`${first.message}${suffix}`, "error");
    if (first.nodeIds.length) {
      flash(
        first.nodeIds.slice(0, -1).map((from, index) => `${from}_${first.nodeIds[index + 1]}`),
      );
    }
  }, [edges, flash, nodes, toast]);

  const save = useCallback(async () => {
    if (saving) return;
    if (!name.trim()) {
      toast("Give the workflow a name first.", "error");
      return;
    }

    const validation = validateGraph(nodes, edges);
    if (!validation.ok) {
      const [first, ...rest] = validation.issues;
      toast(`${first.message}${rest.length ? ` (+${rest.length} more)` : ""}`, "error");
      return;
    }

    setSaving(true);
    try {
      const body = graphToDraft(name, cron, nodes, edges);
      const saved = creating
        ? await apiJson<WorkflowDefinition>("/api/workflows", getToken, {
            method: "POST",
            body,
          })
        : await apiJson<WorkflowDefinition>(`/api/workflows/${selectedId}`, getToken, {
            method: "PUT",
            body,
          });

      // Preserve the canvas layout: match the saved jobs back onto the nodes
      // that produced them (by task key) and keep their positions.
      const previousByKey = new Map(nodes.map(node => [node.data.taskKey, node]));
      const idByKey = new Map(saved.jobs.map(job => [job.taskKey, job.id]));
      const savedNodes: DagNode[] = saved.jobs.map(job => {
        const previous = previousByKey.get(job.taskKey);
        return {
          id: job.id,
          type: "dag",
          position: previous?.position ?? { x: 80, y: 120 },
          data: {
            taskKey: job.taskKey,
            payload: JSON.stringify(job.commandPayload ?? {}, null, 2),
            maxRetries: job.maxRetries,
            timeoutSeconds: job.timeoutSeconds,
          },
        };
      });
      const savedEdges: Edge[] = [];
      for (const job of saved.jobs) {
        for (const parentKey of job.dependsOn) {
          const source = idByKey.get(parentKey);
          if (source) savedEdges.push(makeEdge(source, job.id));
        }
      }

      setSelectedId(saved.id);
      setCreating(false);
      setNodes(savedNodes);
      setEdges(savedEdges);
      setName(saved.name);
      setCron(saved.cronSchedule);
      setDirty(false);
      window.localStorage.setItem(SELECTED_KEY, saved.id);

      const list = await loadWorkflows();
      if (!list.some(workflow => workflow.id === saved.id)) {
        toast("Saved, but the workflow list is stale. Reload to see it.", "info");
      }
      toast("Workflow saved.", "success");
    } catch (error) {
      fail(error, "Could not save the workflow.");
    } finally {
      setSaving(false);
    }
  }, [creating, cron, edges, fail, getToken, loadWorkflows, name, nodes, saving, selectedId, toast]);

  const run = useCallback(async () => {
    if (running) return;
    if (!selectedId || creating) {
      toast("Save the workflow before running it.", "info");
      return;
    }
    if (dirty) {
      toast("Save your changes before running.", "info");
      return;
    }

    setRunning(true);
    try {
      const started = await apiJson<RunDetail>(
        `/api/workflows/${selectedId}/trigger`,
        getToken,
        { method: "POST" },
      );

      setView("editor");
      setStreamLines([]);
      seededRun.current = null;
      setRunDetail(started);
      setActiveRunId(started.runId);
      void loadRuns(selectedId).catch(() => undefined);
      toast("Run started.", "success");
    } catch (error) {
      fail(error, "Could not start the run.");
    } finally {
      setRunning(false);
    }
  }, [creating, dirty, fail, getToken, loadRuns, running, selectedId, toast]);

  const selectRun = (runId: string) => {
    setActiveRunId(runId);
    setRunDetail(null);
    setStreamLines([]);
    seededRun.current = null;
    setView("editor");
  };

  const newWorkflow = () => {
    if (dirty) toast("Unsaved changes discarded.", "info");
    startNew();
  };

  /* ------------------------------------------------------------ shortcuts */

  const saveRef = useRef(save);
  saveRef.current = save;
  const runRef = useRef(run);
  runRef.current = run;

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      const mod = event.metaKey || event.ctrlKey;
      if (!mod) return;

      if (event.key.toLowerCase() === "s") {
        event.preventDefault();
        void saveRef.current();
      } else if (event.key === "Enter") {
        event.preventDefault();
        void runRef.current();
      }
    };

    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, []);

  /* ------------------------------------------------------------------ view */

  const selectedNode = nodes.find(node => node.id === selectedNodeId) ?? null;
  const selectedRunNode =
    selectedNode && runDetail
      ? (runDetail.nodes.find(node => node.jobDefinitionId === selectedNode.id) ??
        runDetail.nodes.find(node => node.taskKey === selectedNode.data.taskKey) ??
        null)
      : null;

  const activeRun = runs.find(item => item.runId === activeRunId) ?? null;

  return (
    <div className="app">
      <TopBar
        user={user!}
        workflows={workflows}
        selectedId={selectedId}
        creating={creating}
        name={name}
        cron={cron}
        dirty={dirty}
        saving={saving}
        running={running}
        view={view}
        runs={runs}
        activeRunId={activeRunId}
        connection={connection}
        onNameChange={value => {
          setName(value);
          markDirty();
        }}
        onCronChange={value => {
          setCron(value);
          markDirty();
        }}
        onSelectWorkflow={selectWorkflow}
        onNewWorkflow={newWorkflow}
        onViewChange={setView}
        onSelectRun={selectRun}
        onSave={() => void save()}
        onRun={() => void run()}
        onSignOut={() => void signOut()}
      />

      <div className="workspace">
        <main className="main">
          {view === "editor" ? (
            <>
              <FlowCanvas
                nodes={displayNodes}
                edges={displayEdges}
                validation={validateGraph(nodes, edges)}
                readOnly={false}
                onNodesChange={onNodesChange}
                onEdgesChange={onEdgesChange}
                onConnect={onConnect}
                onSelectNode={setSelectedNodeId}
                onAddJob={addJob}
                onAutoLayout={autoLayout}
                onValidate={validate}
              />

              {loading ? (
                <div className="empty-state" style={{ position: "absolute", inset: 0 }}>
                  <span className="conn connecting">
                    <span className="dot" aria-hidden="true" />
                    loading workflow
                  </span>
                </div>
              ) : null}

              {!loading && nodes.length === 0 ? (
                <div className="empty-state" style={{ position: "absolute", inset: 0 }}>
                  <h3>This graph is empty</h3>
                  <p>Add a job to start building the workflow.</p>
                  <button type="button" className="btn btn-primary" onClick={addJob}>
                    Add Job
                  </button>
                </div>
              ) : null}

              {selectedNode ? (
                <Inspector
                  node={selectedNode}
                  nodes={nodes}
                  edges={edges.map(edge => ({ source: edge.source, target: edge.target }))}
                  runNode={selectedRunNode}
                  logs={streamLines}
                  readOnly={false}
                  onChange={updateNode}
                  onAddDependency={addDependency}
                  onRemoveDependency={removeDependency}
                  onDelete={deleteNode}
                  onClose={() => setSelectedNodeId(null)}
                />
              ) : null}
            </>
          ) : (
            <RunHistory
              runs={runs}
              activeRunId={activeRunId}
              onSelectRun={selectRun}
            />
          )}
        </main>
      </div>

      {/* Status line keeps the last run's outcome visible in history view. */}
      {view === "history" && activeRun ? (
        <div className="toasts" aria-hidden="true" style={{ display: "none" }} />
      ) : null}
    </div>
  );
}
