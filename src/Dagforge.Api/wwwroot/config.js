// Resolves which Dagforge API and Neon Auth branch the dashboard talks to.
//
// The API serves this file with the rest of the dashboard, so same-origin
// requests are correct on the Render deployment and on localhost. A static
// host (Vercel) cannot reach the API through its own origin, so it points at
// the public Render service instead.
//
// Override before this file loads by setting window.DAGFORGE_API_BASE or
// window.DAGFORGE_AUTH_URL (for example from a deployment-specific snippet).
(function () {
  var host = window.location.hostname;
  var sameOrigin =
    host === "localhost" ||
    host === "127.0.0.1" ||
    host === "::1" ||
    /\.onrender\.com$/i.test(host);

  if (typeof window.DAGFORGE_API_BASE !== "string") {
    window.DAGFORGE_API_BASE = sameOrigin
      ? ""
      : "https://dagforge-control-plane.onrender.com";
  }

  // Managed Better Auth (Neon Auth) lives on the Neon branch, not on the API.
  // These values are public: they identify the branch's auth endpoints.
  if (typeof window.DAGFORGE_AUTH_URL !== "string") {
    window.DAGFORGE_AUTH_URL =
      "https://ep-square-frog-bk6qmqxb.neonauth.c-2.ap-southeast-2.aws.neon.tech/dagforge/auth";
  }
})();
