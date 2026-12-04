/// <reference types="vitest/config" />
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// With VITE_API=real the web app calls /api and /health on its own origin; these
// forward them to the C# API (KREVU_API_URL, default the API's port 5317).
const apiTarget = process.env.KREVU_API_URL ?? 'http://127.0.0.1:5317'
const proxy = {
  '/api': { target: apiTarget, ws: true, changeOrigin: false },
  '/health': { target: apiTarget },
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
  ],
  preview: { proxy },
  server: {
    proxy,
    watch: {
      ignored: ['**/screenshots/**', '**/scripts/**', '**/test-results/**', '**/playwright-report/**', '**/*.bmp'],
    },
  },
  build: {
    // Monaco is one lazy 2.7 MB chunk, loaded only when an editor opens. Local app: fine.
    chunkSizeWarningLimit: 3000,
  },
  test: {
    // Playwright specs live in e2e/ and run with `npm run e2e`.
    include: ['src/**/*.test.ts', 'src/**/*.test.tsx'],
  },
})
