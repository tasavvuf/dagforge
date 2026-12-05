/** Small display formatters shared across the dashboard. */

const relativeFormatter = new Intl.RelativeTimeFormat(undefined, { numeric: "auto" });

export function relativeTime(value: string | null | undefined): string {
  if (!value) return "—";
  const target = new Date(value).getTime();
  const diff = target - Date.now();
  const abs = Math.abs(diff);

  if (abs < 60_000) return "just now";
  if (abs < 3_600_000) return relativeFormatter.format(Math.round(diff / 60_000), "minute");
  if (abs < 86_400_000) return relativeFormatter.format(Math.round(diff / 3_600_000), "hour");
  if (abs < 604_800_000) return relativeFormatter.format(Math.round(diff / 86_400_000), "day");
  return new Date(value).toLocaleDateString([], {
    month: "short",
    day: "numeric",
    year: "numeric",
  });
}

export function absoluteTime(value: string | null | undefined): string {
  if (!value) return "—";
  return new Date(value).toLocaleString([], {
    year: "numeric",
    month: "short",
    day: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
  });
}

/** Elapsed milliseconds between two ISO timestamps, or null when incomplete. */
export function durationMs(
  startedAt: string | null | undefined,
  completedAt: string | null | undefined,
): number | null {
  if (!startedAt) return null;
  const end = completedAt ? new Date(completedAt).getTime() : Date.now();
  return Math.max(0, end - new Date(startedAt).getTime());
}

/** Compact duration label: 840ms, 1.8s, 2m 04s. */
export function formatDuration(ms: number | null | undefined): string {
  if (ms === null || ms === undefined) return "—";
  if (ms < 1000) return `${Math.round(ms)}ms`;
  if (ms < 60_000) return `${(ms / 1000).toFixed(1)}s`;
  const minutes = Math.floor(ms / 60_000);
  const seconds = Math.round((ms % 60_000) / 1000);
  return `${minutes}m ${String(seconds).padStart(2, "0")}s`;
}

export function initials(value: string | null | undefined): string {
  return (
    String(value || "?")
      .split(/[\s@._-]+/)
      .filter(Boolean)
      .slice(0, 2)
      .map(part => part[0]?.toUpperCase() || "")
      .join("") || "?"
  );
}

export function shortId(value: string | null | undefined, length = 8): string {
  return value ? value.slice(0, length) : "—";
}

/** Human summary of a command payload: type + command/url. */
export function commandPreview(payload: Record<string, unknown> | null | undefined): string {
  if (!payload) return "{}";
  const type = typeof payload.type === "string" ? payload.type : "task";
  const detail =
    typeof payload.command === "string"
      ? payload.command
      : typeof payload.url === "string"
        ? payload.url
        : "";
  return detail ? `${type}: ${detail}` : type;
}

/** First line of a payload shown truncated inside a node. */
export function truncate(value: string, max = 46): string {
  if (value.length <= max) return value;
  return `${value.slice(0, max - 1)}…`;
}

export function initialsOfStatus(status: string): string {
  return status.slice(0, 1).toUpperCase();
}

export const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** True when a React Flow node id is a persisted job identifier. */
export function isPersistedId(id: string): boolean {
  return GUID_PATTERN.test(id);
}
