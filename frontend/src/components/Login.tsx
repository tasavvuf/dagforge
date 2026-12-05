import { useState, type FormEvent } from "react";

import { DEMO } from "../lib/config";

interface Props {
  onSignIn: (email: string, password: string) => Promise<void>;
  onSignUp: (email: string, password: string, name: string) => Promise<void>;
}

/** Centered sign-in / sign-up card over the dotted canvas backdrop. */
export function Login({ onSignIn, onSignUp }: Props) {
  const [mode, setMode] = useState<"signin" | "signup">("signin");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [name, setName] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      if (mode === "signin") {
        await onSignIn(email.trim(), password);
      } else {
        await onSignUp(email.trim(), password, name.trim() || "Operator");
      }
    } catch (err) {
      setError((err as Error).message || "Authentication failed.");
    } finally {
      setBusy(false);
    }
  };

  const useDemo = async () => {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      await onSignIn(DEMO.email, DEMO.password);
    } catch (err) {
      setError((err as Error).message || "Could not sign in to the demo account.");
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="auth">
      <div className="auth-card">
        <div className="auth-brand">
          <span className="mark" aria-hidden="true">
            <svg viewBox="0 0 32 32" fill="none">
              <path d="M6 8h8l6 8-6 8H6l6-8z" fill="currentColor" />
              <path d="M18 8h8l-6 8 6 8h-8l-6-8z" fill="currentColor" opacity="0.55" />
            </svg>
          </span>
          <span>
            <span className="name">Dagforge</span>
            <br />
            <span className="tag">DAG control plane</span>
          </span>
        </div>

        <p className="auth-copy">
          Design workflow graphs, watch lease-based execution live, and inspect
          per-job logs — end to end.
        </p>

        <div className="auth-tabs" role="tablist">
          <button
            type="button"
            role="tab"
            aria-selected={mode === "signin"}
            className={mode === "signin" ? "is-active" : ""}
            onClick={() => setMode("signin")}
          >
            Sign in
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={mode === "signup"}
            className={mode === "signup" ? "is-active" : ""}
            onClick={() => setMode("signup")}
          >
            Create account
          </button>
        </div>

        <form className="auth-form" onSubmit={submit}>
          {mode === "signup" ? (
            <div className="field">
              <label htmlFor="auth-name">Name</label>
              <input
                id="auth-name"
                className="input"
                value={name}
                autoComplete="name"
                placeholder="Ada Lovelace"
                onChange={event => setName(event.target.value)}
              />
            </div>
          ) : null}

          <div className="field">
            <label htmlFor="auth-email">Email</label>
            <input
              id="auth-email"
              className="input mono"
              type="email"
              required
              value={email}
              autoComplete="email"
              placeholder="you@example.com"
              onChange={event => setEmail(event.target.value)}
            />
          </div>

          <div className="field">
            <label htmlFor="auth-password">Password</label>
            <input
              id="auth-password"
              className="input"
              type="password"
              required
              minLength={8}
              value={password}
              autoComplete={mode === "signin" ? "current-password" : "new-password"}
              placeholder="••••••••"
              onChange={event => setPassword(event.target.value)}
            />
          </div>

          {error ? <div className="auth-error">{error}</div> : null}

          <button type="submit" className="btn btn-primary" style={{ height: 32 }} disabled={busy}>
            {busy ? "Working…" : mode === "signin" ? "Sign in" : "Create account"}
          </button>
        </form>

        <div className="auth-divider">or</div>

        <button
          type="button"
          className="btn"
          style={{ width: "100%", height: 32 }}
          onClick={useDemo}
          disabled={busy}
        >
          Use the demo account
        </button>

        <p className="auth-hint">
          <code>demo@dagforge.dev</code> · <code>operator@dagforge.dev</code>
        </p>
      </div>
    </div>
  );
}
