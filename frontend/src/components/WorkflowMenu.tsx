import { useEffect, useRef, useState } from "react";

import type { WorkflowSummary } from "../lib/types";

interface Props {
  workflows: WorkflowSummary[];
  selectedId: string | null;
  onSelect: (id: string) => void;
  onNew: () => void;
}

/** Breadcrumb popover: searchable workflow switcher plus the new-workflow action. */
export function WorkflowMenu({ workflows, selectedId, onSelect, onNew }: Props) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const containerRef = useRef<HTMLDivElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (!open) return;

    const onPointerDown = (event: PointerEvent) => {
      if (!containerRef.current?.contains(event.target as Node)) {
        setOpen(false);
      }
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setOpen(false);
      }
    };

    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("keydown", onKeyDown);
    searchRef.current?.focus();

    return () => {
      document.removeEventListener("pointerdown", onPointerDown);
      document.removeEventListener("keydown", onKeyDown);
    };
  }, [open]);

  const needle = query.trim().toLowerCase();
  const matches = needle
    ? workflows.filter(workflow => workflow.name.toLowerCase().includes(needle))
    : workflows;

  const choose = (id: string) => {
    setOpen(false);
    setQuery("");
    onSelect(id);
  };

  return (
    <div className="popover" ref={containerRef}>
      <button
        type="button"
        className="crumb-root"
        aria-expanded={open}
        aria-haspopup="menu"
        onClick={() => setOpen(value => !value)}
      >
        Workflows
        <svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.5" aria-hidden="true">
          <path d="m6 9 6 6 6-6" />
        </svg>
      </button>

      {open ? (
        <div className="dropdown dropdown-left" style={{ minWidth: 320 }} role="menu">
          <div className="field" style={{ marginBottom: 6 }}>
            <input
              ref={searchRef}
              className="input"
              type="search"
              placeholder="Search workflows"
              value={query}
              onChange={event => setQuery(event.target.value)}
              aria-label="Search workflows"
            />
          </div>

          <div className="dropdown-title">{workflows.length} workflows</div>

          {matches.length === 0 ? (
            <div className="dropdown-empty">
              {workflows.length ? "No workflow matches that search." : "No workflows yet."}
            </div>
          ) : (
            matches.map(workflow => (
              <button
                key={workflow.id}
                type="button"
                role="menuitem"
                className={`dropdown-item${workflow.id === selectedId ? " is-active" : ""}`}
                onClick={() => choose(workflow.id)}
              >
                <span
                  className={`status-dot${workflow.id === selectedId ? " Succeeded" : ""}`}
                  aria-hidden="true"
                />
                <span className="grow">{workflow.name}</span>
                <span className="meta">
                  {workflow.jobCount} jobs · {workflow.cronSchedule ?? "manual"}
                </span>
              </button>
            ))
          )}

          <div className="dropdown-sep" />

          <button
            type="button"
            role="menuitem"
            className="dropdown-item"
            onClick={() => {
              setOpen(false);
              setQuery("");
              onNew();
            }}
          >
            <span className="status-dot" aria-hidden="true" style={{ background: "#e4e4e7" }} />
            <span className="grow">New workflow</span>
            <span className="meta">⌘N</span>
          </button>
        </div>
      ) : null}
    </div>
  );
}
