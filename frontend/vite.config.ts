import { fileURLToPath, URL } from "node:url";
import { loadEnv } from "vite";
import { defineConfig } from "vitest/config";
import react from "@vitejs/plugin-react";

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), "");

  return {
    plugins: [react()],
    resolve: {
      alias: {
        "@": fileURLToPath(new URL("./src", import.meta.url)),
      },
    },
    build: {
      chunkSizeWarningLimit: 700,
      rolldownOptions: {
        output: {
          codeSplitting: {
            groups: [
              {
                name: "vendor-react",
                test: /node_modules[\\/](react|react-dom|react-router|@tanstack)/,
              },
              {
                name: "vendor-antd-icons",
                test: /node_modules[\\/]@ant-design[\\/]icons/,
              },
              {
                name: "vendor-rc",
                test: /node_modules[\\/](rc-|@rc-component)/,
              },
              {
                name: "vendor-antd",
                test: /node_modules[\\/](antd|@ant-design)/,
              },
            ],
          },
        },
      },
    },
    server: {
      host: true,
      port: 5173,

      strictPort: true,
      proxy: {
        "/api": {
          target: env.API_PROXY_TARGET || "http://localhost:8080",
          ws: true,
          changeOrigin: true,
        },
      },
    },
    test: {
      globals: true,
      environment: "jsdom",
      setupFiles: ["./src/test/setup.ts"],
      css: true,

      testTimeout: 60_000,
    },
  };
});
