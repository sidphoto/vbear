import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// In dev, Vite proxies the SignalR hub and API to the Host (dotnet run --headless on port 5080).
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      "/hubs": { target: "http://127.0.0.1:5080", ws: true },
      "/api": "http://127.0.0.1:5080",
    },
  },
});
