/** Resolves which Dagforge API and Neon Auth branch the dashboard talks to.
 *
 * The API serves the built bundle with the rest of the dashboard, so
 * same-origin requests are correct on the Render deployment and on localhost.
 * A static host (Vercel) cannot reach the API through its own origin, so it
 * points at the public Render service instead.
 *
 * Override before this module loads by assigning `window.DAGFORGE_API_BASE`
 * or `window.DAGFORGE_AUTH_URL`.
 */

declare global {
  interface Window {
    DAGFORGE_API_BASE?: string;
    DAGFORGE_AUTH_URL?: string;
  }
}

const host = window.location.hostname;
const sameOrigin =
  host === "localhost" ||
  host === "127.0.0.1" ||
  host === "::1" ||
  /\.onrender\.com$/i.test(host);

const rawApiBase =
  typeof window.DAGFORGE_API_BASE === "string"
    ? window.DAGFORGE_API_BASE
    : sameOrigin
      ? ""
      : "https://dagforge-control-plane.onrender.com";

/** Origin of the Dagforge REST/SignalR control plane ("" means same origin). */
export const API_BASE = rawApiBase.replace(/\/+$/, "");

/** Managed Better Auth (Neon Auth) branch URL. Public: it only identifies the branch. */
export const AUTH_URL = (
  typeof window.DAGFORGE_AUTH_URL === "string"
    ? window.DAGFORGE_AUTH_URL
    : "https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth"
).replace(/\/+$/, "");

/** Demo credentials offered by the one-click sign-in button. */
export const DEMO = {
  email: "demo@dagforge.dev",
  password: "DagforgeDemo!2026",
} as const;
