import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

// The build goes straight into Legacy.Mvc, which serves it under /app/.
export default defineConfig({
  base: "/app/",
  plugins: [react()],
  build: { outDir: "../Legacy.Mvc/wwwroot/app", emptyOutDir: true },
});
