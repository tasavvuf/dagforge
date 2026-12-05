import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from "@microsoft/signalr";
import { useEffect, useRef } from "react";

import type { TokenProvider } from "./api";
import { API_BASE } from "./config";

export interface ExecutionLogEvent {
  workflowRunId: string;
  jobExecutionId: string;
  content: string;
  isStderr: boolean;
}

export interface JobCompletedEvent {
  workflowRunId: string;
  jobExecutionId: string;
  status: string;
  workflowRunStatus: string;
}

export type HubStatus = "live" | "connecting" | "offline";

interface Options {
  getToken: TokenProvider;
  /** Connection is only opened once a user is signed in. */
  enabled: boolean;
  runId: string | null;
  onLog: (event: ExecutionLogEvent) => void;
  onJobCompleted: (event: JobCompletedEvent) => void;
  onStatus: (status: HubStatus) => void;
}

const RETRY_DELAY_MS = 5_000;

/**
 * Owns the SignalR connection to `/hubs/executions`, joins the active run's
 * group, and reports the connection state. The 2-second REST poll elsewhere in
 * the app remains the fallback when WebSockets are blocked.
 */
export function useExecutionHub({
  getToken,
  enabled,
  runId,
  onLog,
  onJobCompleted,
  onStatus,
}: Options): void {
  const connectionRef = useRef<HubConnection | null>(null);
  const retryRef = useRef<number | null>(null);
  const joinedRef = useRef<string | null>(null);
  const runIdRef = useRef<string | null>(runId);

  const handlersRef = useRef({ onLog, onJobCompleted, onStatus });
  handlersRef.current = { onLog, onJobCompleted, onStatus };

  runIdRef.current = runId;

  const join = async (connection: HubConnection, target: string | null) => {
    if (connection.state !== HubConnectionState.Connected) return;
    try {
      if (joinedRef.current && joinedRef.current !== target) {
        await connection.invoke("LeaveRun", joinedRef.current).catch(() => undefined);
        joinedRef.current = null;
      }
      if (target && joinedRef.current !== target) {
        await connection.invoke("JoinRun", target);
        joinedRef.current = target;
      }
    } catch (error) {
      console.warn("Could not join the run group.", error);
    }
  };

  // Connection lifecycle.
  useEffect(() => {
    if (!enabled) {
      handlersRef.current.onStatus("offline");
      return;
    }

    let disposed = false;

    const connect = async () => {
      if (disposed) return;

      handlersRef.current.onStatus(
        connectionRef.current ? "connecting" : "connecting",
      );

      const connection = new HubConnectionBuilder()
        .withUrl(`${API_BASE}/hubs/executions`, {
          accessTokenFactory: () => getToken(),
          // The dashboard is hosted on a different origin than the API.
          withCredentials: false,
        })
        .withAutomaticReconnect([0, 2_000, 5_000, 10_000])
        .configureLogging(LogLevel.Warning)
        .build();

      connection.on("ExecutionLog", (event: ExecutionLogEvent) => {
        handlersRef.current.onLog(event);
      });

      connection.on("JobCompleted", (event: JobCompletedEvent) => {
        handlersRef.current.onJobCompleted(event);
      });

      connection.onreconnecting(() => handlersRef.current.onStatus("connecting"));
      connection.onreconnected(() => {
        handlersRef.current.onStatus("live");
        void join(connection, runIdRef.current);
      });
      connection.onclose(() => {
        handlersRef.current.onStatus("offline");
        if (disposed) return;
        if (retryRef.current === null) {
          retryRef.current = window.setTimeout(() => {
            retryRef.current = null;
            void connect();
          }, RETRY_DELAY_MS);
        }
      });

      try {
        await connection.start();
        if (disposed) {
          await connection.stop().catch(() => undefined);
          return;
        }
        connectionRef.current = connection;
        handlersRef.current.onStatus("live");
        await join(connection, runIdRef.current);
      } catch (error) {
        console.warn("SignalR connection failed.", error);
        handlersRef.current.onStatus("offline");
        await connection.stop().catch(() => undefined);
        if (disposed) return;
        if (retryRef.current === null) {
          retryRef.current = window.setTimeout(() => {
            retryRef.current = null;
            void connect();
          }, RETRY_DELAY_MS);
        }
      }
    };

    void connect();

    return () => {
      disposed = true;
      if (retryRef.current !== null) {
        window.clearTimeout(retryRef.current);
        retryRef.current = null;
      }
      joinedRef.current = null;
      const connection = connectionRef.current;
      connectionRef.current = null;
      if (connection) {
        void connection.stop().catch(() => undefined);
      }
      handlersRef.current.onStatus("offline");
    };
  }, [enabled, getToken]);

  // Follow the active run without rebuilding the connection.
  useEffect(() => {
    const connection = connectionRef.current;
    if (!enabled || !connection) return;
    void join(connection, runId);
  }, [enabled, runId]);
}
