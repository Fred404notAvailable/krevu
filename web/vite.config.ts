/// <reference types="vitest/config" />
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
  ],
  server: {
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
    include: ['src/**/*.test.ts'],
  },
})
