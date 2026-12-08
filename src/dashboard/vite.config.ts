/// <reference types="vitest/config" />
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  // d3-scale and d3-shape stay out of the app chunk so the entry stays under Vite's 500 kB warning.
  // Every tab draws a chart, and Positions is the first page, so the chunk loads with the first paint.
  // zod, which parses every API answer, is its own chunk too, so the tabs' layout keeps the entry under it.
  build: {
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (id.includes("node_modules/d3-")) {
            return "d3";
          }
          if (id.includes("node_modules/zod")) {
            return "zod";
          }
        },
      },
    },
  },
  // The unit tier (CONVENTIONS.md §8): component tests in jsdom, the network stubbed by MSW.
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
  },
})
