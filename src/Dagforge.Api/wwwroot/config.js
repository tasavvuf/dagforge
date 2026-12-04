// Resolves which Dagforge API the dashboard talks to.
//
// The API serves this file with the rest of the dashboard, so same-origin
// requests are correct on the Render deployment and on localhost. A static
// host (Vercel) cannot reach the API through its own origin, so it points at
// the public Render service instead.
//
// Override before this file loads by setting window.DAGFORGE_API_BASE (for
// example from a deployment-specific config snippet).
(function () {
  if (typeof window.DAGFORGE_API_BASE === "string") {
    return;
  }

  var host = window.location.hostname;
  var sameOrigin =
    host === "localhost" ||
    host === "127.0.0.1" ||
    host === "::1" ||
    /\.onrender\.com$/i.test(host);

  window.DAGFORGE_API_BASE = sameOrigin
    ? ""
    : "https://dagforge-control-plane.onrender.com";
})();
