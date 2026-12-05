import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { resolve } from "node:path";

// The dashboard is a static bundle served by the ASP.NET API (Render) and by
// Vercel. Building straight into the API's wwwroot keeps a single source of
// truth for the deployed files, so both hosts always ship the same UI.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: resolve(__dirname, "../src/Dagforge.Api/wwwroot"),
    emptyOutDir: true,
    sourcemap: false,
    chunkSizeWarningLimit: 1200,
  },
  server: {
    port: 5173,
    strictPort: false,
    proxy: {
      "/api": "http://localhost:5050",
      "/health": "http://localhost:5050",
      "/hubs": { target: "http://localhost:5050", ws: true },
    },
  },
});
