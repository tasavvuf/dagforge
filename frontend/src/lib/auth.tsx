import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from "react";
import { createAuthClient } from "@neon/auth";

import { ApiError, type TokenProvider } from "./api";
import { AUTH_URL } from "./config";
import type { CurrentUser } from "./types";

type AuthStatus = "loading" | "anon" | "authed";

/** Shape of the Better Auth client used by the dashboard. */
interface AuthClient {
  signIn: { email: (input: { email: string; password: string }) => Promise<AuthResult> };
  signUp: {
    email: (input: { email: string; password: string; name?: string }) => Promise<AuthResult>;
  };
  signOut: () => Promise<unknown>;
  getSession: () => Promise<SessionResult>;
  getJWTToken?: () => Promise<string | null>;
}

interface AuthResult {
  data?: unknown;
  error?: { message?: string } | null;
}

interface SessionResult {
  data?: {
    session?: { token?: string | null } | null;
    user?: { id?: string; email?: string; name?: string | null } | null;
  } | null;
}

interface AuthContextValue {
  status: AuthStatus;
  user: CurrentUser | null;
  getToken: TokenProvider;
  signIn: (email: string, password: string) => Promise<void>;
  signUp: (email: string, password: string, name: string) => Promise<void>;
  signOut: () => Promise<void>;
  /** Drops the local session after the API rejects the bearer token. */
  expire: () => void;
}

const AuthContext = createContext<AuthContextValue | null>(null);

function decodeExpiry(token: string): number | null {
  try {
    const payload = JSON.parse(
      atob(token.split(".")[1].replace(/-/g, "+").replace(/_/g, "/")),
    ) as { exp?: number };
    return typeof payload.exp === "number" ? payload.exp * 1000 : null;
  } catch {
    return null;
  }
}

/** True when the string looks like the three-part JWT the API verifies. */
function isJwt(token: string | null | undefined): token is string {
  return Boolean(token) && token!.split(".").length === 3;
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [status, setStatus] = useState<AuthStatus>("loading");
  const [user, setUser] = useState<CurrentUser | null>(null);

  const clientRef = useRef<AuthClient | null>(null);
  const tokenRef = useRef<string | null>(null);
  const expiresRef = useRef(0);

  if (clientRef.current === null) {
    clientRef.current = createAuthClient(AUTH_URL) as unknown as AuthClient;
  }

  const applySession = useCallback((result: SessionResult) => {
    const sessionUser = result.data?.user;
    if (!result.data?.session || !sessionUser) {
      throw new Error("The auth service returned no session.");
    }

    const token = result.data.session.token ?? null;
    tokenRef.current = isJwt(token) ? token : null;
    expiresRef.current = tokenRef.current
      ? (decodeExpiry(tokenRef.current) ?? Date.now() + 5 * 60_000)
      : 0;

    setUser({
      id: sessionUser.id ?? "",
      email: sessionUser.email ?? null,
      name: sessionUser.name ?? null,
    });
    setStatus("authed");
  }, []);

  const getToken = useCallback<TokenProvider>(async (force = false) => {
    const now = Date.now();
    if (
      !force &&
      isJwt(tokenRef.current) &&
      now < expiresRef.current - 30_000
    ) {
      return tokenRef.current;
    }

    const client = clientRef.current!;
    const result = await client.getSession();
    let token = result?.data?.session?.token ?? null;

    if (!isJwt(token)) {
      token = (await client.getJWTToken?.()) ?? null;
    }

    if (!isJwt(token)) {
      throw new ApiError("Your session expired. Please sign in again.", 401);
    }

    tokenRef.current = token;
    expiresRef.current = decodeExpiry(token) ?? now + 5 * 60_000;
    return token;
  }, []);

  const signIn = useCallback(
    async (email: string, password: string) => {
      const result = await clientRef.current!.signIn.email({ email, password });
      if (result?.error) {
        throw new Error(result.error.message || "Authentication failed.");
      }

      const session = await clientRef.current!.getSession();
      if (!session?.data?.session) {
        throw new Error("Signed in, but the session was not returned. Try again.");
      }
      applySession(session);
    },
    [applySession],
  );

  const signUp = useCallback(
    async (email: string, password: string, name: string) => {
      const result = await clientRef.current!.signUp.email({ email, password, name });
      if (result?.error) {
        throw new Error(result.error.message || "Authentication failed.");
      }

      const session = await clientRef.current!.getSession();
      if (!session?.data?.session) {
        throw new Error("Account created, but the session was not returned. Try signing in.");
      }
      applySession(session);
    },
    [applySession],
  );

  const clearSession = useCallback(() => {
    tokenRef.current = null;
    expiresRef.current = 0;
    setUser(null);
    setStatus("anon");
  }, []);

  const signOut = useCallback(async () => {
    try {
      await clientRef.current?.signOut();
    } catch (error) {
      console.warn("Sign out failed.", error);
    }
    clearSession();
  }, [clearSession]);

  const expire = useCallback(() => {
    clearSession();
  }, [clearSession]);

  // Restore an existing browser session on first paint.
  useEffect(() => {
    let cancelled = false;

    (async () => {
      try {
        const session = await clientRef.current!.getSession();
        if (cancelled) return;
        if (session?.data?.session) {
          applySession(session);
        } else {
          setStatus("anon");
        }
      } catch (error) {
        console.warn("Session lookup failed.", error);
        if (!cancelled) setStatus("anon");
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [applySession]);

  const value = useMemo<AuthContextValue>(
    () => ({ status, user, getToken, signIn, signUp, signOut, expire }),
    [status, user, getToken, signIn, signUp, signOut, expire],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) {
    throw new Error("useAuth must be used inside <AuthProvider>.");
  }
  return context;
}
